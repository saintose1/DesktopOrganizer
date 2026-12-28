#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <commctrl.h>
#include <stdint.h>
#include <stdio.h>
#if defined(_MSC_VER)
#include <intrin.h>
#endif
#include "ShellHookProtocol.h"

namespace {

constexpr UINT_PTR kSubclassId = 0x444F5348u;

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
volatile LONG g_activeCallbacks = 0;

struct SubclassCallGuard {
    SubclassCallGuard() { InterlockedIncrement(&g_activeCallbacks); }
    ~SubclassCallGuard() { InterlockedDecrement(&g_activeCallbacks); }
};

// Nested-paint-safe per-HDC clip stack on Explorer's UI thread (protects against nested WM_PRINTCLIENT / Alt-Tab thumbnails):
struct SavedDcEntry {
    HDC hdc;
    int savedDc;
    DWORD_PTR item;
};
constexpr int kMaxDcStack = 4;
SavedDcEntry g_dcStack[kMaxDcStack]{};
int g_dcStackDepth = 0;

inline void AtomicInc(volatile uint32_t* target) {
    InterlockedIncrement(reinterpret_cast<volatile LONG*>(target));
}

inline void AtomicSet(volatile uint32_t* target, uint32_t value) {
    InterlockedExchange(reinterpret_cast<volatile LONG*>(target), static_cast<LONG>(value));
}

inline uint32_t LoadAcquire(const volatile uint32_t* target) {
#if defined(_MSC_VER)
    uint32_t value = *target;
    _ReadBarrier();
    return value;
#else
    return __atomic_load_n(target, __ATOMIC_ACQUIRE);
#endif
}

inline void AcquireFence() {
#if defined(_MSC_VER)
    _ReadBarrier();
#else
    __atomic_thread_fence(__ATOMIC_ACQUIRE);
#endif
}

void PushClipDc(HDC hdc, int savedDc, DWORD_PTR item) {
    if (g_dcStackDepth < kMaxDcStack) {
        g_dcStack[g_dcStackDepth++] = { hdc, savedDc, item };
    }
}

void RestoreClipDc(HDC hdc, bool matchItem, DWORD_PTR item) {
    for (int i = g_dcStackDepth - 1; i >= 0; --i) {
        if (g_dcStack[i].hdc == hdc && (!matchItem || g_dcStack[i].item == item)) {
            RestoreDC(hdc, g_dcStack[i].savedDc);
            for (int j = i; j < g_dcStackDepth - 1; ++j) {
                g_dcStack[j] = g_dcStack[j + 1];
            }
            --g_dcStackDepth;
            if (matchItem) return;
        }
    }
}

bool TryReadItemDrawRule(uint32_t idx, bool& outHideAll, uint8_t& outRule, DoFenceClipRect& outClip, bool& outHasClip) {
    outHideAll = false;
    outRule = DO_ITEM_NORMAL;
    outHasClip = false;
    if (!g_state) return false;

    for (int attempt = 0; attempt < 4; ++attempt) {
        uint32_t gen1 = LoadAcquire(&g_state->generation);
        if ((gen1 & 1u) != 0) {
            YieldProcessor();
            continue;
        }

        bool hideAll = LoadAcquire(&g_state->hideAll) != 0;
        uint8_t rule = DO_ITEM_NORMAL;
        DoFenceClipRect clip{};
        bool hasClip = false;

        if (!hideAll) {
            uint32_t ruleCount = LoadAcquire(&g_state->itemRuleCount);
            if (ruleCount > DO_MAX_ITEMS) ruleCount = DO_MAX_ITEMS;
            if (idx < ruleCount) {
                rule = g_state->itemRules[idx];
                if (rule >= DO_ITEM_CLIP_BASE) {
                    uint32_t fenceIdx = static_cast<uint32_t>(rule - DO_ITEM_CLIP_BASE);
                    uint32_t fenceCount = LoadAcquire(&g_state->fenceCount);
                    if (fenceCount > DO_MAX_FENCES) fenceCount = DO_MAX_FENCES;
                    if (fenceIdx < fenceCount) {
                        clip = g_state->fences[fenceIdx];
                        hasClip = true;
                    }
                }
            }
        }

        AcquireFence();
        uint32_t gen2 = LoadAcquire(&g_state->generation);
        if (gen1 == gen2) {
            outHideAll = hideAll;
            outRule = rule;
            outClip = clip;
            outHasClip = hasClip;
            return true;
        }
    }
    return false;
}

bool TrySnapshotFences(bool& outHideAll, uint32_t& outCount, DoFenceClipRect (&outFences)[DO_MAX_FENCES]) {
    outHideAll = false;
    outCount = 0;
    if (!g_state) return false;

    for (int attempt = 0; attempt < 4; ++attempt) {
        uint32_t gen1 = LoadAcquire(&g_state->generation);
        if ((gen1 & 1u) != 0) {
            YieldProcessor();
            continue;
        }

        bool hideAll = LoadAcquire(&g_state->hideAll) != 0;
        uint32_t count = LoadAcquire(&g_state->fenceCount);
        if (count > DO_MAX_FENCES) count = DO_MAX_FENCES;
        for (uint32_t i = 0; i < count; ++i) {
            outFences[i] = g_state->fences[i];
        }

        AcquireFence();
        uint32_t gen2 = LoadAcquire(&g_state->generation);
        if (gen1 == gen2) {
            outHideAll = hideAll;
            outCount = count;
            return true;
        }
    }
    return false;
}

void RegisterMessages() {
    if (g_msgAttach == 0) g_msgAttach = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Attach.v1");
    if (g_msgDetach == 0) g_msgDetach = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Detach.v1");
    if (g_msgRefresh == 0) g_msgRefresh = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Refresh.v1");
}

DWORD WINAPI UnloadSelfThread(LPVOID param) {
    HMODULE mod = static_cast<HMODULE>(param);
    // Wait for all in-flight subclass callbacks to return plus a settle window before unloading.
    for (int waited = 0; waited < 5000; waited += 25) {
        Sleep(25);
        if (InterlockedCompareExchange(&g_activeCallbacks, 0, 0) == 0 && waited >= 200) {
            break;
        }
    }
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
    SubclassCallGuard callGuard;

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

            if (!LoadAcquire(&g_state->active)) {
                return DefSubclassProc(hwnd, msg, wParam, lParam);
            }

            auto* cd = reinterpret_cast<NMLVCUSTOMDRAW*>(lParam);
            switch (cd->nmcd.dwDrawStage) {
                case CDDS_PREPAINT: {
                    AtomicInc(&g_state->customDrawPrePaint);
                    RestoreClipDc(cd->nmcd.hdc, false, 0);
                    LRESULT base = DefSubclassProc(hwnd, msg, wParam, lParam);
                    return base | CDRF_NOTIFYITEMDRAW;
                }
                case CDDS_ITEMPREPAINT: {
                    AtomicInc(&g_state->customDrawItemPre);
                    // Defensive cleanup if a previous item on this HDC skipped post-paint:
                    RestoreClipDc(cd->nmcd.hdc, false, 0);

                    bool hideAll = false;
                    uint8_t rule = DO_ITEM_NORMAL;
                    DoFenceClipRect clip{};
                    bool hasClip = false;
                    uint32_t idx = static_cast<uint32_t>(cd->nmcd.dwItemSpec);
                    if (!TryReadItemDrawRule(idx, hideAll, rule, clip, hasClip)) {
                        break;
                    }

                    if (hideAll) {
                        AtomicInc(&g_state->customDrawSkipped);
                        return CDRF_SKIPDEFAULT;
                    }

                    if (rule == DO_ITEM_HIDDEN) {
                        AtomicInc(&g_state->customDrawSkipped);
                        return CDRF_SKIPDEFAULT;
                    }

                    if (rule >= DO_ITEM_CLIP_BASE && hasClip) {
                        if (clip.right <= clip.left || clip.bottom <= clip.top) {
                            AtomicInc(&g_state->customDrawSkipped);
                            return CDRF_SKIPDEFAULT;
                        }
                        int saved = SaveDC(cd->nmcd.hdc);
                        if (saved != 0) {
                            IntersectClipRect(cd->nmcd.hdc, clip.left, clip.top, clip.right, clip.bottom);
                            PushClipDc(cd->nmcd.hdc, saved, cd->nmcd.dwItemSpec);
                            AtomicInc(&g_state->customDrawClipped);
                            LRESULT base = DefSubclassProc(hwnd, msg, wParam, lParam);
                            if ((base & CDRF_SKIPDEFAULT) != 0) {
                                RestoreClipDc(cd->nmcd.hdc, true, cd->nmcd.dwItemSpec);
                                return base;
                            }
                            return base | CDRF_NOTIFYPOSTPAINT;
                        }
                    }
                    break;
                }
                case CDDS_ITEMPOSTPAINT: {
                    LRESULT base = DefSubclassProc(hwnd, msg, wParam, lParam);
                    RestoreClipDc(cd->nmcd.hdc, true, cd->nmcd.dwItemSpec);
                    return base;
                }
                case CDDS_POSTPAINT: {
                    RestoreClipDc(cd->nmcd.hdc, false, 0);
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
    if (!g_state || !LoadAcquire(&g_state->active) || idx < 0) return false;
    bool hideAll = false;
    uint8_t rule = DO_ITEM_NORMAL;
    DoFenceClipRect clip{};
    bool hasClip = false;
    if (!TryReadItemDrawRule(static_cast<uint32_t>(idx), hideAll, rule, clip, hasClip)) return false;
    if (hideAll) return true;
    if (rule == DO_ITEM_HIDDEN) return true;
    if (rule >= DO_ITEM_CLIP_BASE && hasClip) {
        return !PointInRect(clip, x, y);
    }
    return false;
}

LRESULT CALLBACK ListViewSubclassProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam, UINT_PTR uIdSubclass, DWORD_PTR dwRefData) {
    (void)uIdSubclass;
    (void)dwRefData;
    SubclassCallGuard callGuard;

    if (msg == WM_NCDESTROY) {
        DetachInExplorer(false);
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    if (g_state && !IsHostAlive()) {
        DetachInExplorer(true);
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    if (g_state && LoadAcquire(&g_state->active)) {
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
                bool hideAll = false;
                uint32_t fenceCount = 0;
                DoFenceClipRect fences[DO_MAX_FENCES];
                if (TrySnapshotFences(hideAll, fenceCount, fences) && !hideAll) {
                    for (uint32_t i = 0; i < fenceCount; ++i) {
                        if ((fences[i].flags & DO_FENCE_FLAG_COLLAPSED) == 0 &&
                            PointInRect(fences[i], x, y)) {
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

        if (msg == WM_MOUSEWHEEL && !LoadAcquire(&g_state->hideAll)) {
            // Preserve Ctrl+Wheel desktop icon zoom!
            if ((GET_KEYSTATE_WPARAM(wParam) & MK_CONTROL) == 0) {
                POINT pt{ static_cast<short>(LOWORD(lParam)), static_cast<short>(HIWORD(lParam)) };
                POINT client = pt;
                if (ScreenToClient(hwnd, &client)) {
                    bool hideAll = false;
                    uint32_t fenceCount = 0;
                    DoFenceClipRect fences[DO_MAX_FENCES];
                    if (TrySnapshotFences(hideAll, fenceCount, fences) && !hideAll) {
                        // Check in reverse order so top-most Fence wins on overlap:
                        for (int i = static_cast<int>(fenceCount) - 1; i >= 0; --i) {
                            const auto& f = fences[i];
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
    }

    return DefSubclassProc(hwnd, msg, wParam, lParam);
}

void ReleaseSharedResources(bool clearAttached, HWND* outHost) {
    if (outHost) *outHost = nullptr;
    if (g_state) {
        if (outHost) *outHost = reinterpret_cast<HWND>(static_cast<uintptr_t>(g_state->hostWindow));
        if (clearAttached) AtomicSet(&g_state->attached, 0);
        UnmapViewOfFile(g_state);
        g_state = nullptr;
    }
    if (g_shmHandle) {
        CloseHandle(g_shmHandle);
        g_shmHandle = nullptr;
    }
    g_defView = nullptr;
    g_iconList = nullptr;
    g_dcStackDepth = 0;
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

    ReleaseSharedResources(true, &host);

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

void AttachInExplorer(HWND defView, HWND iconList, UINT_PTR session) {
    if (g_subclassed) return;
    if (!defView || !iconList || !IsWindow(defView) || !IsWindow(iconList)) return;

    wchar_t name[96];
    if (!session || swprintf_s(name, L"Local\\DesktopOrganizer.ShellHook.v1.%016llX",
        static_cast<unsigned long long>(session)) < 0) return;
    HANDLE mapping = OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, name);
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
    g_dcStackDepth = 0;

    if (!SetWindowSubclass(defView, DefViewSubclassProc, kSubclassId, 0)) {
        ReleaseSharedResources(false, nullptr);
        g_pinnedModule = nullptr;
        FreeLibrary(pinned); // WH_CALLWNDPROC still holds a refcount during bootstrap.
        return;
    }
    if (!SetWindowSubclass(iconList, ListViewSubclassProc, kSubclassId, 0)) {
        RemoveWindowSubclass(defView, DefViewSubclassProc, kSubclassId);
        ReleaseSharedResources(false, nullptr);
        g_pinnedModule = nullptr;
        FreeLibrary(pinned);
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
            AttachInExplorer(cwp->hwnd, reinterpret_cast<HWND>(cwp->lParam), cwp->wParam);
        }
    }
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

} // namespace

extern "C" {

__declspec(dllexport) BOOL WINAPI DO_AttachSession(HWND defView, HWND iconList, uint64_t session) {
    if (!defView || !iconList || !IsWindow(defView) || !IsWindow(iconList)) return FALSE;
    RegisterMessages();
    DWORD explorerPid = 0;
    DWORD threadId = GetWindowThreadProcessId(iconList, &explorerPid);
    if (threadId == 0 || explorerPid == 0) return FALSE;

    // Brief WH_CALLWNDPROC strictly on Explorer's desktop thread to install SetWindowSubclass,
    // then immediately unhook so zero global/thread hooks remain active.
    HHOOK bootstrapHook = SetWindowsHookExW(WH_CALLWNDPROC, &BootstrapCallWndProc, g_module, threadId);
    if (!bootstrapHook) return FALSE;

    DWORD_PTR result = 0;
    SendMessageTimeoutW(defView, g_msgAttach, static_cast<WPARAM>(session), reinterpret_cast<LPARAM>(iconList), SMTO_ABORTIFHUNG, 2000, &result);

    UnhookWindowsHookEx(bootstrapHook);
    return TRUE;
}

__declspec(dllexport) BOOL WINAPI DO_Detach(HWND defView) {
    if (!defView || !IsWindow(defView)) return FALSE;
    RegisterMessages();
    DWORD_PTR result = 0;
    return SendMessageTimeoutW(defView, g_msgDetach, 0, 0, SMTO_ABORTIFHUNG, 2000, &result) != 0 && result == 1 ? TRUE : FALSE;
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
    }
    // Never call RemoveWindowSubclass / CreateThread / USER32 APIs inside DLL_PROCESS_DETACH under OS loader lock.
    return TRUE;
}
