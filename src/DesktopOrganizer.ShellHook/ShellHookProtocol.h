#pragma once

#include <stdint.h>

// Shared binary protocol between DesktopOrganizer.App (C#) and DesktopOrganizer.ShellHook.dll (C++ inside explorer.exe).
// All coordinates in FenceClipRect are in SysListView32 CLIENT coordinates.

static constexpr uint32_t DO_SHM_VERSION = 1;
static constexpr uint32_t DO_SHM_MAGIC = 0x444F5348u; // 'DOSH'
static constexpr uint32_t DO_MAX_FENCES = 64;
static constexpr uint32_t DO_MAX_ITEMS = 2048;

static constexpr uint32_t DO_FENCE_FLAG_COLLAPSED  = 1u << 0;
static constexpr uint32_t DO_FENCE_FLAG_SCROLLABLE = 1u << 1;
static constexpr uint32_t DO_FENCE_FLAG_ANIMATING  = 1u << 2;

static constexpr uint8_t DO_ITEM_NORMAL = 0;
static constexpr uint8_t DO_ITEM_HIDDEN = 1;
static constexpr uint8_t DO_ITEM_CLIP_BASE = 2; // rule >= 2 => clip to fences[rule - 2]

// Messages posted from explorer.exe to hostWindow:
static constexpr uint32_t DO_WM_QUICKHIDE    = 0x8000 + 0x101; // WM_APP + 0x101: empty-desktop double-click
static constexpr uint32_t DO_WM_FENCE_WHEEL  = 0x8000 + 0x102; // wParam = fenceIndex | (delta << 16), lParam = screen MAKELPARAM(x,y)
static constexpr uint32_t DO_WM_DETACHED     = 0x8000 + 0x103; // subclass detached

#pragma pack(push, 8)
struct DoFenceClipRect {
    int32_t left;
    int32_t top;
    int32_t right;
    int32_t bottom;
    uint32_t flags;
    uint32_t reserved;
};

struct DoShellHookState {
    uint32_t version;
    uint32_t magic;
    uint64_t hostWindow;
    uint32_t hostPid;
    volatile uint32_t generation;
    volatile uint32_t active;
    volatile uint32_t hideAll;
    volatile uint32_t fenceCount;
    volatile uint32_t itemRuleCount;

    // Telemetry written inside explorer.exe (read-only for host):
    volatile uint32_t attached;
    volatile uint32_t customDrawPrePaint;
    volatile uint32_t customDrawItemPre;
    volatile uint32_t customDrawSkipped;
    volatile uint32_t customDrawClipped;
    volatile uint32_t wheelEvents;
    volatile uint32_t dblClickEvents;
    volatile uint32_t hitTestsFiltered;

    DoFenceClipRect fences[DO_MAX_FENCES];
    uint8_t itemRules[DO_MAX_ITEMS];
};
#pragma pack(pop)

static_assert(sizeof(DoFenceClipRect) == 24, "DoFenceClipRect size mismatch");
static_assert(sizeof(DoShellHookState) == 3656, "DoShellHookState size mismatch");
