#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <commctrl.h>
#include <stdint.h>
#include "ShellHookProtocol.h"

namespace {

constexpr UINT_PTR kSubclassId = 0x444F5348u;
constexpr wchar_t kShmName[] = L"Local\\DesktopOrganizer.ShellHook.v1";

HMODULE g_module = nullptr;
UINT g_msgAttach = 0;
UINT g_msgDetach = 0;
UINT g_msgRefresh = 0;

// In-Explorer state (accessed ONLY on Explorer's single desktop UI thread):
HWND g_defView = nullptr;
HWND g_iconList = nullptr;
HANDLE g_shmHandle = nullptr;
DoShellHookState* g_state = nullptr;
bool g_subclassed = false;
HMODULE g_pinnedModule = nullptr;

// Per-item clip state during a single sequential WM_PAINT/NM_CUSTOMDRAW pass on Explorer's UI thread:
int g_savedDc = 0;
DWORD_PTR g_clippedItem = static_cast<DWORD_PTR>(-1);

// Host-side temporary bootstrap hook handle:
HHOOK g_bootstrapHook = nullptr;

inline void AtomicInc(volatile uint32_t* target) {
    InterlockedIncrement(reinterpret_cast<volatile LONG*>(target));
}

inline void AtomicSet(volatile uint32_t* target, uint32_t value) {
    InterlockedExchange(reinterpret_cast<volatile LONG*>(target), static_cast<LONG>(value));
}

void RegisterMessages() {
    if (g_msgAttach == 0) g_msgAttach = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Attach.v1");
    if (g_msgDetach == 0) g_msgDetach = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Detach.v1");
    if (g_msgRefresh == 0) g_msgRefresh = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Refresh.v1");
}

DWORD WINAPI UnloadSelfThread(LPVOID param) {
    HMODULE mod = static_cast<HMODULE>(param);
    Sleep(50);
    FreeLibraryAndExitThread(mod, 0);
}

bool IsHostAlive() {
    if (!g_state || g_state->magic != DO_SHM_MAGIC || g_state->version != DO_SHM_VERSION) return false;
    HWND host = reinterpret_cast<HWND>(static_cast<uintptr_t>(g_state->hostWindow));
    return host != nullptr && IsWindow(host) != FALSE;
}

void DetachInExplorer(bool repaint);

LRESULT CALLBACK DefViewSubclassProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam, UINT_PTR uIdSubclass, DWORD_PTR dwRefData) {
    (void)uIdSubclass;
    (void)dwRefData;

    if (msg == g_msgDetach) {
        DetachInExplorer(true);
        return 1;
    }

    if (msg == g_msgRefresh) {
        if (!IsHostAlive()) {
            DetachInExplorer(true);
            return 0;
        }
        if (g_iconList && IsWindow(g_iconList)) {
            InvalidateRect(g_iconList, nullptr, TRUE);
            UpdateWindow(g_iconList);
        }
        return 1;
    }

    if (msg == WM_NCDESTROY) {
        DetachInExplorer(false);
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    if (msg == WM_NOTIFY && lParam != 0) {
        auto* hdr = reinterpret_cast<NMHDR*>(lParam);
        if (hdr->hwndFrom == g_iconList && hdr->code == static_cast<UINT>(NM_CUSTOMDRAW)) {
            if (!IsHostAlive()) {
                DetachInExplorer(true);
                return DefSubclassProc(hwnd, msg, wParam, lParam);
            }

            if (!g_state->active) {
                return DefSubclassProc(hwnd, msg, wParam, lParam);
            }

            auto* cd = reinterpret_cast<NMLVCUSTOMDRAW*>(lParam);
            switch (cd->nmcd.dwDrawStage) {
                case CDDS_PREPAINT: {
                    AtomicInc(&g_state->customDrawPrePaint);
                    g_savedDc = 0;
                    g_clippedItem = static_cast<DWORD_PTR>(-1);
                    LRESULT base = DefSubclassProc(hwnd, msg, wParam, lParam);
                    return base | CDRF_NOTIFYITEMDRAW;
                }
                case CDDS_ITEMPREPAINT: {
                    AtomicInc(&g_state->customDrawItemPre);
                    // Defensive cleanup if a previous item skipped post-paint:
                    if (g_savedDc != 0) {
                        RestoreDC(cd->nmcd.hdc, g_savedDc);
                        g_savedDc = 0;
                        g_clippedItem = static_cast<DWORD_PTR>(-1);
                    }

                    if (g_state->hideAll) {
                        AtomicInc(&g_state->customDrawSkipped);
                        return CDRF_SKIPDEFAULT;
                    }

                    uint32_t idx = static_cast<uint32_t>(cd->nmcd.dwItemSpec);
                    uint32_t ruleCount = g_state->itemRuleCount;
                    if (ruleCount > DO_MAX_ITEMS) ruleCount = DO_MAX_ITEMS;

                    uint8_t rule = (idx < ruleCount) ? g_state->itemRules[idx] : DO_ITEM_NORMAL;
                    if (rule == DO_ITEM_HIDDEN) {
                        AtomicInc(&g_state->customDrawSkipped);
                        return CDRF_SKIPDEFAULT;
                    }

                    if (rule >= DO_ITEM_CLIP_BASE) {
                        uint32_t fenceIdx = static_cast<uint32_t>(rule - DO_ITEM_CLIP_BASE);
                        uint32_t fenceCount = g_state->fenceCount;
                        if (fenceCount > DO_MAX_FENCES) fenceCount = DO_MAX_FENCES;
                        if (fenceIdx < fenceCount) {
                            const DoFenceClipRect& clip = g_state->fences[fenceIdx];
                            if (clip.right <= clip.left || clip.bottom <= clip.top) {
                                AtomicInc(&g_state->customDrawSkipped);
                                return CDRF_SKIPDEFAULT;
                            }
                            int saved = SaveDC(cd->nmcd.hdc);
                            if (saved != 0) {
                                IntersectClipRect(cd->nmcd.hdc, clip.left, clip.top, clip.right, clip.bottom);
                                g_savedDc = saved;
                                g_clippedItem = cd->nmcd.dwItemSpec;
                                AtomicInc(&g_state->customDrawClipped);
                                LRESULT base = DefSubclassProc(hwnd, msg, wParam, lParam);
                                return base | CDRF_NOTIFYPOSTPAINT;
                            }
                        }
                    }
                    break;
                }
                case CDDS_ITEMPOSTPAINT: {
                    if (g_savedDc != 0 && cd->nmcd.dwItemSpec == g_clippedItem) {
                        LRESULT base = DefSubclassProc(hwnd, msg, wParam, lParam);
                        RestoreDC(cd->nmcd.hdc, g_savedDc);
                        g_savedDc = 0;
                        g_clippedItem = static_cast<DWORD_PTR>(-1);
                        return base;
                    }
                    break;
                }
                case CDDS_POSTPAINT: {
                    if (g_savedDc != 0) {
                        RestoreDC(cd->nmcd.hdc, g_savedDc);
                        g_savedDc = 0;
                        g_clippedItem = static_cast<DWORD_PTR>(-1);
                    }
                    break;
                }
                default:
                    break;
            }
        }
    }

    return DefSubclassProc(hwnd, msg, wParam, lParam);
}

bool PointInRect(const DoFenceClipRect& r, int32_t x, int32_t y) {
    return x >= r.left && x < r.right && y >= r.top && y < r.bottom;
}

bool ShouldSuppressItemAtPoint(int idx, int32_t x, int32_t y) {
    if (!g_state || !g_state->active || idx < 0) return false;
    if (g_state->hideAll) return true;
    uint32_t ruleCount = g_state->itemRuleCount;
    if (ruleCount > DO_MAX_ITEMS) ruleCount = DO_MAX_ITEMS;
    if (static_cast<uint32_t>(idx) >= ruleCount) return false;

    uint8_t rule = g_state->itemRules[idx];
    if (rule == DO_ITEM_HIDDEN) return true;
    if (rule >= DO_ITEM_CLIP_BASE) {
        uint32_t fenceIdx = static_cast<uint32_t>(rule - DO_ITEM_CLIP_BASE);
        uint32_t fenceCount = g_state->fenceCount;
        if (fenceCount > DO_MAX_FENCES) fenceCount = DO_MAX_FENCES;
        if (fenceIdx < fenceCount) {
            return !PointInRect(g_state->fences[fenceIdx], x, y);
        }
    }
    return false;
}

LRESULT CALLBACK ListViewSubclassProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam, UINT_PTR uIdSubclass, DWORD_PTR dwRefData) {
    (void)uIdSubclass;
    (void)dwRefData;

    if (msg == WM_NCDESTROY) {
        DetachInExplorer(false);
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    if (g_state && !IsHostAlive()) {
        DetachInExplorer(true);
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    if (g_state && g_state->active) {
        if (msg == LVM_HITTEST || msg == LVM_SUBITEMHITTEST) {
            LRESULT hit = DefSubclassProc(hwnd, msg, wParam, lParam);
            if (hit >= 0 && lParam != 0) {
                auto* info = reinterpret_cast<LVHITTESTINFO*>(lParam);
                if (ShouldSuppressItemAtPoint(static_cast<int>(hit), info->pt.x, info->pt.y)) {
                    AtomicInc(&g_state->hitTestsFiltered);
                    info->iItem = -1;
                    info->flags = LVHT_NOWHERE;
                    return -1;
                }
            }
            return hit;
        }

        if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN) {
            int x = static_cast<short>(LOWORD(lParam));
            int y = static_cast<short>(HIWORD(lParam));
            LVHITTESTINFO ht{};
            ht.pt.x = x;
            ht.pt.y = y;
            LRESULT hit = DefSubclassProc(hwnd, LVM_HITTEST, 0, reinterpret_cast<LPARAM>(&ht));
            if (hit >= 0 && ShouldSuppressItemAtPoint(static_cast<int>(hit), x, y)) {
                AtomicInc(&g_state->hitTestsFiltered);
                if (msg == WM_LBUTTONDOWN) {
                    // Clear selection without activating the hidden/clipped item; keep double-click chain intact.
                    LVITEMW item{};
                    item.stateMask = LVIS_SELECTED | LVIS_FOCUSED;
                    item.state = 0;
                    DefSubclassProc(hwnd, LVM_SETITEMSTATE, static_cast<WPARAM>(-1), reinterpret_cast<LPARAM>(&item));
                    SetFocus(hwnd);
                }
                return 0;
            }
        }

        if (msg == WM_LBUTTONDBLCLK) {
            int x = static_cast<short>(LOWORD(lParam));
            int y = static_cast<short>(HIWORD(lParam));
            LVHITTESTINFO ht{};
            ht.pt.x = x;
            ht.pt.y = y;
            LRESULT hit = DefSubclassProc(hwnd, LVM_HITTEST, 0, reinterpret_cast<LPARAM>(&ht));
            bool onVisibleIcon = (hit >= 0) && !ShouldSuppressItemAtPoint(static_cast<int>(hit), x, y);
            if (!onVisibleIcon) {
                // Only toggle Quick-Hide if the double-click is outside any visible Fence content area.
                bool insideFence = false;
                uint32_t fenceCount = g_state->fenceCount;
                if (fenceCount > DO_MAX_FENCES) fenceCount = DO_MAX_FENCES;
                if (!g_state->hideAll) {
                    for (uint32_t i = 0; i < fenceCount; ++i) {
                        if ((g_state->fences[i].flags & DO_FENCE_FLAG_COLLAPSED) == 0 &&
                            PointInRect(g_state->fences[i], x, y)) {
                            insideFence = true;
                            break;
                        }
                    }
                }
                if (!insideFence) {
                    HWND host = reinterpret_cast<HWND>(static_cast<uintptr_t>(g_state->hostWindow));
                    if (host && IsWindow(host)) {
                        AtomicInc(&g_state->dblClickEvents);
                        PostMessageW(host, DO_WM_QUICKHIDE, 0, lParam);
                        return 0;
                    }
                }
            }
        }

        if (msg == WM_MOUSEWHEEL && !g_state->hideAll) {
            // Preserve Ctrl+Wheel desktop icon zoom!
            if ((GET_KEYSTATE_WPARAM(wParam) & MK_CONTROL) == 0) {
                POINT pt{ static_cast<short>(LOWORD(lParam)), static_cast<short>(HIWORD(lParam)) };
                POINT client = pt;
                if (ScreenToClient(hwnd, &client)) {
                    uint32_t fenceCount = g_state->fenceCount;
                    if (fenceCount > DO_MAX_FENCES) fenceCount = DO_MAX_FENCES;
                    // Check in reverse order so top-most Fence wins on overlap:
                    for (int i = static_cast<int>(fenceCount) - 1; i >= 0; --i) {
                        const auto& f = g_state->fences[i];
                        if ((f.flags & DO_FENCE_FLAG_COLLAPSED) == 0 &&
                            (f.flags & DO_FENCE_FLAG_SCROLLABLE) != 0 &&
                            PointInRect(f, client.x, client.y)) {
                            HWND host = reinterpret_cast<HWND>(static_cast<uintptr_t>(g_state->hostWindow));
                            if (host && IsWindow(host)) {
                                short delta = GET_WHEEL_DELTA_WPARAM(wParam);
                                WPARAM packed = (static_cast<WPARAM>(static_cast<uint16_t>(i))) |
                                                (static_cast<WPARAM>(static_cast<uint16_t>(delta)) << 16);
                                AtomicInc(&g_state->wheelEvents);
                                PostMessageW(host, DO_WM_FENCE_WHEEL, packed, lParam);
                                return 0;
                            }
                        }
                    }
                }
            }
        }
    }

    return DefSubclassProc(hwnd, msg, wParam, lParam);
}

void DetachInExplorer(bool repaint) {
    if (!g_subclassed) return;
    g_subclassed = false;

    HWND list = g_iconList;
    HWND defView = g_defView;
    HWND host = nullptr;

    if (defView && IsWindow(defView)) {
        RemoveWindowSubclass(defView, DefViewSubclassProc, kSubclassId);
    }
    if (list && IsWindow(list)) {
        RemoveWindowSubclass(list, ListViewSubclassProc, kSubclassId);
    }

    if (g_state) {
        host = reinterpret_cast<HWND>(static_cast<uintptr_t>(g_state->hostWindow));
        AtomicSet(&g_state->attached, 0);
        UnmapViewOfFile(g_state);
        g_state = nullptr;
    }
    if (g_shmHandle) {
        CloseHandle(g_shmHandle);
        g_shmHandle = nullptr;
    }

    g_defView = nullptr;
    g_iconList = nullptr;
    g_savedDc = 0;
    g_clippedItem = static_cast<DWORD_PTR>(-1);

    if (repaint && list && IsWindow(list)) {
        InvalidateRect(list, nullptr, TRUE);
    }
    if (host && IsWindow(host)) {
        PostMessageW(host, DO_WM_DETACHED, 0, 0);
    }

    if (g_pinnedModule) {
        HMODULE mod = g_pinnedModule;
        g_pinnedModule = nullptr;
        HANDLE thread = CreateThread(nullptr, 0, UnloadSelfThread, mod, 0, nullptr);
        if (thread) {
            CloseHandle(thread);
        }
    }
}

void AttachInExplorer(HWND defView, HWND iconList) {
    if (g_subclassed) return;
    if (!defView || !iconList || !IsWindow(defView) || !IsWindow(iconList)) return;

    HANDLE mapping = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, kShmName);
    if (!mapping) return;

    auto* state = static_cast<DoShellHookState*>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(DoShellHookState)));
    if (!state || state->magic != DO_SHM_MAGIC || state->version != DO_SHM_VERSION) {
        if (state) UnmapViewOfFile(state);
        CloseHandle(mapping);
        return;
    }

    // Pin our own DLL refcount inside explorer.exe so unhooking WH_CALLWNDPROC doesn't unload us prematurely.
    HMODULE pinned = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, reinterpret_cast<LPCWSTR>(&AttachInExplorer), &pinned)) {
        UnmapViewOfFile(state);
        CloseHandle(mapping);
        return;
    }

    g_shmHandle = mapping;
    g_state = state;
    g_defView = defView;
    g_iconList = iconList;
    g_pinnedModule = pinned;

    if (!SetWindowSubclass(defView, DefViewSubclassProc, kSubclassId, 0)) {
        DetachInExplorer(false);
        return;
    }
    if (!SetWindowSubclass(iconList, ListViewSubclassProc, kSubclassId, 0)) {
        RemoveWindowSubclass(defView, DefViewSubclassProc, kSubclassId);
        DetachInExplorer(false);
        return;
    }

    g_subclassed = true;
    AtomicSet(&g_state->attached, 1);
    InvalidateRect(iconList, nullptr, TRUE);
}

LRESULT CALLBACK BootstrapCallWndProc(int code, WPARAM wParam, LPARAM lParam) {
    if (code >= 0 && lParam != 0) {
        RegisterMessages();
        const auto* cwp = reinterpret_cast<const CWPSTRUCT*>(lParam);
        if (cwp->message == g_msgAttach && !g_subclassed) {
            AttachInExplorer(cwp->hwnd, reinterpret_cast<HWND>(cwp->lParam));
        }
    }
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

} // namespace

extern "C" {

__declspec(dllexport) BOOL WINAPI DO_Attach(HWND defView, HWND iconList) {
    if (!defView || !iconList || !IsWindow(defView) || !IsWindow(iconList)) return FALSE;
    RegisterMessages();
    DWORD explorerPid = 0;
    DWORD threadId = GetWindowThreadProcessId(iconList, &explorerPid);
    if (threadId == 0 || explorerPid == 0) return FALSE;

    // Brief WH_CALLWNDPROC strictly on Explorer's desktop thread to install SetWindowSubclass,
    // then immediately unhook so zero global/thread hooks remain active.
    g_bootstrapHook = SetWindowsHookExW(WH_CALLWNDPROC, &BootstrapCallWndProc, g_module, threadId);
    if (!g_bootstrapHook) return FALSE;

    DWORD_PTR result = 0;
    SendMessageTimeoutW(defView, g_msgAttach, 0, reinterpret_cast<LPARAM>(iconList), SMTO_ABORTIFHUNG, 2000, &result);

    UnhookWindowsHookEx(g_bootstrapHook);
    g_bootstrapHook = nullptr;
    return TRUE;
}

__declspec(dllexport) BOOL WINAPI DO_Detach(HWND defView) {
    if (!defView || !IsWindow(defView)) return FALSE;
    RegisterMessages();
    DWORD_PTR result = 0;
    return SendMessageTimeoutW(defView, g_msgDetach, 0, 0, SMTO_ABORTIFHUNG, 2000, &result) != 0 ? TRUE : FALSE;
}

__declspec(dllexport) BOOL WINAPI DO_Refresh(HWND defView) {
    if (!defView || !IsWindow(defView)) return FALSE;
    RegisterMessages();
    return PostMessageW(defView, g_msgRefresh, 0, 0) != 0 ? TRUE : FALSE;
}

} // extern "C"

BOOL WINAPI DllMain(HINSTANCE hinstDLL, DWORD fdwReason, LPVOID lpvReserved) {
    (void)lpvReserved;
    if (fdwReason == DLL_PROCESS_ATTACH) {
        g_module = hinstDLL;
        DisableThreadLibraryCalls(hinstDLL);
    } else if (fdwReason == DLL_PROCESS_DETACH && lpvReserved == nullptr) {
        if (g_subclassed) {
            DetachInExplorer(false);
        }
    }
    return TRUE;
}
