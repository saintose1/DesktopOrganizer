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
enum class Phase { Detached, Attaching, Attached, Closing };
struct Lifetime {
    HWND view, list, host;
    DWORD ownerThread, hostPid;
    UINT_PTR session;
    HANDLE hostProcess, drained;
    HMODULE pin;
    volatile LONG expired;
};
Lifetime* g_life = nullptr;
Phase g_phase = Phase::Detached;
bool g_viewInstalled = false, g_listInstalled = false, g_removing = false;
unsigned g_depth = 0;
volatile LONG g_ownerThread = 0;
void FinishClose();

constexpr bool Drained(unsigned depth, Phase phase, bool view, bool list) {
    return !depth && phase == Phase::Closing && !view && !list;
}
static_assert(!Drained(0, Phase::Closing, false, true) && !Drained(0, Phase::Closing, true, false), "Partial removal");
static_assert(!Drained(1, Phase::Closing, false, false) && Drained(0, Phase::Closing, false, false), "Nested close");

struct SubclassCallGuard {
    SubclassCallGuard() { ++g_depth; }
    ~SubclassCallGuard() {
        if (Drained(--g_depth, g_phase, g_viewInstalled, g_listInstalled))
            FinishClose();
    }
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

inline uint32_t LoadAcquire(volatile uint32_t* target) {
    return static_cast<uint32_t>(InterlockedCompareExchange(reinterpret_cast<volatile LONG*>(target), 0, 0));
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

// A single writer publishes a complete slot. The single UI-thread reader announces a slot
// and rechecks the publication before copying. Neither side waits for the other.
DoSnapshot g_snapshot{};
uint32_t g_publication = 0;
bool g_haveSnapshot = false;

bool ValidSnapshot(const DoSnapshot& value) {
    if (value.hideAll > 1 || value.fenceCount > DO_MAX_FENCES || value.itemRuleCount > DO_MAX_ITEMS) return false;
    for (uint32_t i = 0; i < value.fenceCount; ++i) {
        const auto& f = value.fences[i];
        if (f.reserved || (f.flags & ~7u) || f.left > f.right || f.top > f.bottom ||
            f.left < -16777216 || f.top < -16777216 || f.right > 16777216 || f.bottom > 16777216) return false;
    }
    for (uint32_t i = 0; i < value.itemRuleCount; ++i)
        if (value.itemRules[i] >= DO_ITEM_CLIP_BASE + value.fenceCount) return false;
    return true;
}

bool ReadSnapshot(bool fresh = false) {
    if (!g_state) return false;
    for (unsigned attempt = 0; attempt < 3; ++attempt) {
        uint32_t publication = LoadAcquire(&g_state->published);
        if (g_haveSnapshot && g_publication == publication) return true;
        uint32_t slot = publication & 3u;
        if (slot >= 3) return false;
        AtomicSet(&g_state->reading, slot);
        if (publication != LoadAcquire(&g_state->published)) {
            AtomicSet(&g_state->reading, UINT32_MAX);
            continue;
        }
        DoSnapshot copy = g_state->slots[slot];
        AtomicSet(&g_state->reading, UINT32_MAX);
        if (!ValidSnapshot(copy)) return false;
        g_snapshot = copy;
        g_publication = publication;
        g_haveSnapshot = true;
        return true;
    }
    return !fresh && g_haveSnapshot;
}

bool TryReadItemDrawRule(uint32_t idx, bool& hideAll, uint8_t& rule, DoFenceClipRect& clip, bool& hasClip) {
    if (!ReadSnapshot()) return false;
    hideAll = g_snapshot.hideAll != 0;
    rule = idx < g_snapshot.itemRuleCount ? g_snapshot.itemRules[idx] : DO_ITEM_NORMAL;
    hasClip = rule >= DO_ITEM_CLIP_BASE;
    if (hasClip) clip = g_snapshot.fences[rule - DO_ITEM_CLIP_BASE];
    return true;
}

bool TrySnapshotFences(bool& hideAll, uint32_t& count, DoFenceClipRect (&fences)[DO_MAX_FENCES]) {
    if (!ReadSnapshot(true)) return false;
    hideAll = g_snapshot.hideAll != 0;
    count = g_snapshot.fenceCount;
    for (uint32_t i = 0; i < count; ++i) fences[i] = g_snapshot.fences[i];
    return true;
}

bool RegisterMessages() {
    if (!g_msgAttach) g_msgAttach = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Attach.v2");
    if (!g_msgDetach) g_msgDetach = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Detach.v2");
    if (!g_msgRefresh) g_msgRefresh = RegisterWindowMessageW(L"DesktopOrganizer.ShellHook.Refresh.v2");
    return g_msgAttach && g_msgDetach && g_msgRefresh;
}

bool OwnedBy(HWND window, DWORD pid, DWORD thread = 0) {
    DWORD actual = 0;
    DWORD tid = GetWindowThreadProcessId(window, &actual);
    return tid && actual == pid && (!thread || tid == thread);
}

bool HostExists(const Lifetime& life) {
    return WaitForSingleObject(life.hostProcess, 0) == WAIT_TIMEOUT && OwnedBy(life.host, life.hostPid);
}

bool IsHostAlive() {
    return g_life && g_state->hostPid == g_life->hostPid && g_state->hostWindow == reinterpret_cast<UINT_PTR>(g_life->host) &&
        !InterlockedCompareExchange(&g_life->expired, 0, 0) && HostExists(*g_life);
}

bool Active() {
    return g_phase == Phase::Attached && LoadAcquire(&g_state->active) && IsHostAlive();
}

void DestroyLifetime(Lifetime* life) {
    if (life->hostProcess) CloseHandle(life->hostProcess);
    if (life->drained) CloseHandle(life->drained);
    HeapFree(GetProcessHeap(), 0, life);
}

// A failed return barrier retains one process-wide safety reference. Never trade a timeout for execution safety.
PVOID volatile g_safetyPin = nullptr;

DWORD WINAPI WatchLifetime(LPVOID context) {
    auto* life = static_cast<Lifetime*>(context);
    DWORD_PTR result = 0;
    for (;;) {
        DWORD wait = WaitForSingleObject(life->drained, 3000);
        if (wait == WAIT_OBJECT_0) break;
        if (wait != WAIT_TIMEOUT) return 1; // The live callbacks still own the context and its pin.
        if (!life->expired && HostExists(*life) &&
            SendMessageTimeoutW(life->host, WM_NULL, 0, 0, SMTO_BLOCK | SMTO_ERRORONEXIT, 10000, &result)) continue;
        InterlockedExchange(&life->expired, 1);
        if (OwnedBy(life->view, GetCurrentProcessId(), life->ownerThread))
            PostMessageW(life->view, g_msgDetach, life->session, 0);
        if (OwnedBy(life->list, GetCurrentProcessId(), life->ownerThread))
            PostMessageW(life->list, g_msgDetach, life->session, 0);
    }

    // Only the outermost guard signals drained, after BOTH registrations are gone. There are no
    // dispatching calls after SetEvent. A fresh synchronous dispatch on that same UI thread
    // proves it also left the last callback epilogue. Never wait on the UI thread itself.
    HWND barrier = OwnedBy(life->view, GetCurrentProcessId(), life->ownerThread) ? life->view : life->list;
    bool returned = OwnedBy(barrier, GetCurrentProcessId(), life->ownerThread) &&
        SendMessageTimeoutW(barrier, WM_NULL, 0, 0, SMTO_BLOCK | SMTO_ERRORONEXIT, 2000, &result) &&
        OwnedBy(barrier, GetCurrentProcessId(), life->ownerThread);
    HMODULE pin = life->pin;
    DestroyLifetime(life);
    if (!returned && !InterlockedCompareExchangePointer(&g_safetyPin, pin, nullptr)) return 0;
    FreeLibraryAndExitThread(pin, 0);
}

bool DetachInExplorer(bool repaint, HWND destroyed = nullptr);

bool PassThrough(HWND window, UINT msg, WPARAM wParam, LRESULT& reply) {
    if (msg == WM_NCDESTROY) {
        DetachInExplorer(false, window);
        return true;
    }
    if (msg == g_msgDetach) {
        reply = g_life && g_life->session == wParam && DetachInExplorer(true);
        return true;
    }
    if (g_phase == Phase::Closing) DetachInExplorer(false);
    else if (g_phase == Phase::Attached && !Active()) DetachInExplorer(true);
    return g_phase != Phase::Attached;
}

LRESULT CALLBACK DefViewSubclassProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam, UINT_PTR uIdSubclass, DWORD_PTR dwRefData) {
    (void)uIdSubclass;
    SubclassCallGuard callGuard;
    LRESULT reply = -1;
    if (!g_life || dwRefData != g_life->session || PassThrough(hwnd, msg, wParam, reply))
        return reply == -1 ? DefSubclassProc(hwnd, msg, wParam, lParam) : reply;

    if (msg == g_msgRefresh) {
        if (wParam != g_life->session || !Active()) return 0;
        if (g_iconList && IsWindow(g_iconList)) {
            InvalidateRect(g_iconList, nullptr, TRUE);
            UpdateWindow(g_iconList);
        }
        return 1;
    }

    if (msg == WM_NOTIFY && lParam != 0) {
        auto* hdr = reinterpret_cast<NMHDR*>(lParam);
        if (hdr->hwndFrom == g_iconList && hdr->code == static_cast<UINT>(NM_CUSTOMDRAW)) {
            if (!Active()) {
                return DefSubclassProc(hwnd, msg, wParam, lParam);
            }

            auto* cd = reinterpret_cast<NMLVCUSTOMDRAW*>(lParam);
            switch (cd->nmcd.dwDrawStage) {
                case CDDS_PREPAINT: {
                    AtomicInc(&g_state->customDrawPrePaint);
                    RestoreClipDc(cd->nmcd.hdc, false, 0);
                    LRESULT base = DefSubclassProc(hwnd, msg, wParam, lParam);
                    return Active() ? base | CDRF_NOTIFYITEMDRAW : base;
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
                            if (!Active() || (base & CDRF_SKIPDEFAULT) != 0) {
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
    SubclassCallGuard callGuard;
    LRESULT reply = -1;
    if (!g_life || dwRefData != g_life->session || PassThrough(hwnd, msg, wParam, reply))
        return reply == -1 ? DefSubclassProc(hwnd, msg, wParam, lParam) : reply;

    if (Active()) {
        if (msg == LVM_HITTEST || msg == LVM_SUBITEMHITTEST) {
            LRESULT hit = DefSubclassProc(hwnd, msg, wParam, lParam);
            if (Active() && hit >= 0 && lParam != 0) {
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
            if (!Active()) return DefSubclassProc(hwnd, msg, wParam, lParam);
            if (hit >= 0 && ShouldSuppressItemAtPoint(static_cast<int>(hit), x, y)) {
                AtomicInc(&g_state->hitTestsFiltered);
                if (msg == WM_LBUTTONDOWN) {
                    // Clear selection without activating the hidden/clipped item; keep double-click chain intact.
                    LVITEMW item{};
                    item.stateMask = LVIS_SELECTED | LVIS_FOCUSED;
                    item.state = 0;
                    DefSubclassProc(hwnd, LVM_SETITEMSTATE, static_cast<WPARAM>(-1), reinterpret_cast<LPARAM>(&item));
                    if (Active()) SetFocus(hwnd);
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
            if (!Active()) return DefSubclassProc(hwnd, msg, wParam, lParam);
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
                    HWND host = g_life->host;
                    if (Active()) {
                        AtomicInc(&g_state->dblClickEvents);
                        PostMessageW(host, DO_WM_QUICKHIDE, static_cast<WPARAM>(g_publication) << 32, static_cast<LPARAM>(g_life->session));
                        return 0;
                    }
                }
            }
        }

        if (msg == WM_MOUSEWHEEL) {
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
                                HWND host = g_life->host;
                                if (Active()) {
                                    short delta = GET_WHEEL_DELTA_WPARAM(wParam);
                                    WPARAM packed = (static_cast<WPARAM>(static_cast<uint16_t>(i))) |
                                                    (static_cast<WPARAM>(static_cast<uint16_t>(delta)) << 16);
                                    AtomicInc(&g_state->wheelEvents);
                                    PostMessageW(host, DO_WM_FENCE_WHEEL, packed | (static_cast<WPARAM>(g_publication) << 32), static_cast<LPARAM>(g_life->session));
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

void FinishClose() {
    Lifetime* life = g_life;
    InterlockedExchange64(reinterpret_cast<volatile LONG64*>(&g_state->ackSession), static_cast<LONG64>(~life->session));
    AtomicSet(&g_state->attached, 0);
    g_haveSnapshot = false;
    UnmapViewOfFile(g_state);
    CloseHandle(g_shmHandle);
    g_state = nullptr;
    g_shmHandle = nullptr;
    g_defView = g_iconList = nullptr;
    g_dcStackDepth = 0;
    g_life = nullptr;
    g_phase = Phase::Detached;
    InterlockedExchange(&g_ownerThread, 0);
    SetEvent(life->drained);
}

bool DetachInExplorer(bool repaint, HWND destroyed) {
    if (!g_life) return false;
    bool first = g_phase != Phase::Closing;
    g_phase = Phase::Closing;
    AtomicSet(&g_state->attached, 2);
    if (g_removing && destroyed == g_defView) g_viewInstalled = false;
    if (g_removing && destroyed == g_iconList) g_listInstalled = false;
    if (g_removing) return false;
    g_removing = true;
    if (g_viewInstalled && (RemoveWindowSubclass(g_defView, DefViewSubclassProc, kSubclassId) || destroyed == g_defView))
        g_viewInstalled = false;
    if (g_listInstalled && (RemoveWindowSubclass(g_iconList, ListViewSubclassProc, kSubclassId) || destroyed == g_iconList))
        g_listInstalled = false;
    g_removing = false;
    if (g_viewInstalled || g_listInstalled) AtomicSet(&g_state->error, ERROR_BUSY);
    if (first && repaint && OwnedBy(g_iconList, GetCurrentProcessId(), g_life->ownerThread))
        InvalidateRect(g_iconList, nullptr, TRUE);
    if (!g_viewInstalled && !g_listInstalled && HostExists(*g_life))
        PostMessageW(g_life->host, DO_WM_DETACHED, 0, static_cast<LPARAM>(g_life->session));
    return !g_viewInstalled && !g_listInstalled;
}

void AttachInExplorer(HWND defView, HWND iconList, UINT_PTR session) {
    DWORD tid = GetCurrentThreadId();
    if (!session || !OwnedBy(defView, GetCurrentProcessId(), tid) ||
        !OwnedBy(iconList, GetCurrentProcessId(), tid) || GetParent(iconList) != defView) return;
    if (InterlockedCompareExchange(&g_ownerThread, static_cast<LONG>(tid), 0)) return;

    wchar_t name[96];
    swprintf_s(name, L"Local\\DesktopOrganizer.ShellHook.v2.%016llX", static_cast<unsigned long long>(session));
    HANDLE mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name);
    auto* state = mapping ? static_cast<DoShellHookState*>(MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(DoShellHookState))) : nullptr;
    auto* life = static_cast<Lifetime*>(HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, sizeof(Lifetime)));
    HANDLE watcher = nullptr;
    if (life && state && state->magic == DO_SHM_MAGIC && state->version == DO_SHM_VERSION &&
        state->stateSize == sizeof(DoShellHookState) && state->session == session && LoadAcquire(&state->active)) {
        life->view = defView;
        life->list = iconList;
        life->session = session;
        life->ownerThread = tid;
        life->host = reinterpret_cast<HWND>(static_cast<UINT_PTR>(state->hostWindow));
        life->hostPid = state->hostPid;
        life->hostProcess = OpenProcess(SYNCHRONIZE, FALSE, life->hostPid);
        life->drained = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (life->hostProcess && life->drained && HostExists(*life) &&
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, reinterpret_cast<LPCWSTR>(&AttachInExplorer), &life->pin))
            watcher = CreateThread(nullptr, 0, WatchLifetime, life, 0, nullptr);
    }
    if (!watcher) {
        if (life) {
            if (life->pin) FreeLibrary(life->pin); // bootstrap still owns the code, no subclass installed
            DestroyLifetime(life);
        }
        if (state) UnmapViewOfFile(state);
        if (mapping) CloseHandle(mapping);
        InterlockedExchange(&g_ownerThread, 0);
        return;
    }
    CloseHandle(watcher);
    g_shmHandle = mapping;
    g_state = state;
    g_life = life;
    g_defView = defView;
    g_iconList = iconList;
    g_phase = Phase::Attaching;
    SubclassCallGuard guard;
    g_viewInstalled = SetWindowSubclass(defView, DefViewSubclassProc, kSubclassId, session) != FALSE;
    if (g_viewInstalled && g_phase == Phase::Attaching)
        g_listInstalled = SetWindowSubclass(iconList, ListViewSubclassProc, kSubclassId, session) != FALSE;
    if (!g_viewInstalled || !g_listInstalled || g_phase != Phase::Attaching || !LoadAcquire(&state->active)) {
        AtomicSet(&state->error, ERROR_INVALID_STATE);
        DetachInExplorer(false);
        return;
    }
    g_phase = Phase::Attached;
    InterlockedExchange64(reinterpret_cast<volatile LONG64*>(&state->ackSession), static_cast<LONG64>(session));
    AtomicSet(&state->attached, 1);
    InvalidateRect(iconList, nullptr, TRUE);
}

LRESULT CALLBACK BootstrapCallWndProc(int code, WPARAM wParam, LPARAM lParam) {
    if (code >= 0 && lParam != 0 && RegisterMessages()) {
        const auto* cwp = reinterpret_cast<const CWPSTRUCT*>(lParam);
        if (cwp->message == g_msgAttach) {
            AttachInExplorer(cwp->hwnd, reinterpret_cast<HWND>(cwp->lParam), cwp->wParam);
        }
    }
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

} // namespace

extern "C" {

__declspec(dllexport) BOOL WINAPI DO_AttachV2(HWND defView, HWND iconList, uint64_t session) {
    if (!defView || !iconList || !IsWindow(defView) || !IsWindow(iconList)) return FALSE;
    if (!RegisterMessages()) return FALSE;
    DWORD explorerPid = 0;
    DWORD threadId = GetWindowThreadProcessId(iconList, &explorerPid);
    if (!threadId || !explorerPid || !OwnedBy(defView, explorerPid, threadId)) return FALSE;

    // Brief WH_CALLWNDPROC strictly on Explorer's desktop thread to install SetWindowSubclass,
    // then immediately unhook so zero global/thread hooks remain active.
    HHOOK bootstrapHook = SetWindowsHookExW(WH_CALLWNDPROC, &BootstrapCallWndProc, g_module, threadId);
    if (!bootstrapHook) return FALSE;

    DWORD_PTR result = 0;
    auto sent = SendMessageTimeoutW(defView, g_msgAttach, static_cast<WPARAM>(session), reinterpret_cast<LPARAM>(iconList), SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, 2000, &result);

    if (!UnhookWindowsHookEx(bootstrapHook)) return FALSE;
    return sent != 0;
}

__declspec(dllexport) BOOL WINAPI DO_DetachV2(HWND defView, UINT_PTR session) {
    if (!defView || !IsWindow(defView)) return FALSE;
    if (!RegisterMessages()) return FALSE;
    DWORD_PTR result = 0;
    return SendMessageTimeoutW(defView, g_msgDetach, session, 0, SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, 2000, &result) != 0 && result == 1 ? TRUE : FALSE;
}

__declspec(dllexport) BOOL WINAPI DO_RefreshV2(HWND defView, UINT_PTR session) {
    if (!defView || !IsWindow(defView)) return FALSE;
    if (!RegisterMessages()) return FALSE;
    return PostMessageW(defView, g_msgRefresh, session, 0) != 0 ? TRUE : FALSE;
}

} // extern "C"

BOOL WINAPI DllMain(HINSTANCE hinstDLL, DWORD fdwReason, LPVOID lpvReserved) {
    (void)lpvReserved;
    if (fdwReason == DLL_PROCESS_ATTACH) {
        g_module = hinstDLL;
    }
    // Never call RemoveWindowSubclass / CreateThread / USER32 APIs inside DLL_PROCESS_DETACH under OS loader lock.
    return TRUE;
}
