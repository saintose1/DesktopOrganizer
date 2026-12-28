#pragma once

#include <stdint.h>
#include <stddef.h>

// Shared binary protocol between DesktopOrganizer.App (C#) and DesktopOrganizer.ShellHook.dll (C++ inside explorer.exe).
// All coordinates in FenceClipRect are in SysListView32 CLIENT coordinates.

static constexpr uint32_t DO_SHM_VERSION = 2;
static constexpr uint32_t DO_SHM_MAGIC = 0x444F5348u; // 'DOSH'
static constexpr uint32_t DO_MAX_FENCES = 64;
static constexpr uint32_t DO_MAX_ITEMS = 2048;

static constexpr uint32_t DO_FENCE_FLAG_COLLAPSED  = 1u << 0;
static constexpr uint32_t DO_FENCE_FLAG_SCROLLABLE = 1u << 1;
static constexpr uint32_t DO_FENCE_FLAG_ANIMATING  = 1u << 2;

static constexpr uint8_t DO_ITEM_NORMAL = 0;
static constexpr uint8_t DO_ITEM_HIDDEN = 1;
static constexpr uint8_t DO_ITEM_CLIP_BASE = 2; // rule >= 2 => clip to fences[rule - 2]

// Messages posted to hostWindow carry the session in lParam and publication in the high DWORD of wParam.
static constexpr uint32_t DO_WM_QUICKHIDE    = 0x8000 + 0x101; // signed client x,y in low DWORD
static constexpr uint32_t DO_WM_FENCE_WHEEL  = 0x8000 + 0x102; // wParam = fenceIndex | (delta << 16)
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

struct DoSnapshot {
    uint32_t hideAll, fenceCount, itemRuleCount;
    DoFenceClipRect fences[DO_MAX_FENCES];
    uint8_t itemRules[DO_MAX_ITEMS];
};

struct DoShellHookState {
    uint32_t version, magic;
    uint64_t hostWindow;
    uint32_t hostPid, stateSize;
    uint64_t session;
    volatile uint32_t active, published; // host
    volatile uint32_t reading, attached; // Explorer
    volatile uint64_t ackSession;

    volatile uint32_t customDrawPrePaint;
    volatile uint32_t customDrawItemPre;
    volatile uint32_t customDrawSkipped;
    volatile uint32_t customDrawClipped;
    volatile uint32_t wheelEvents;
    volatile uint32_t dblClickEvents;
    volatile uint32_t hitTestsFiltered;

    volatile uint32_t error;
    DoSnapshot slots[3];
    volatile uint32_t quickHideAttempts; // v2 tail padding, successful posts use dblClickEvents
};
#pragma pack(pop)

static_assert(offsetof(DoShellHookState, quickHideAttempts) == 10876, "telemetry ABI");
static_assert(sizeof(DoFenceClipRect) == 24, "DoFenceClipRect size mismatch");
static_assert(sizeof(UINT_PTR) == 8 && sizeof(DoSnapshot) == 3596, "x64 snapshot ABI");
static_assert(offsetof(DoSnapshot, itemRules) == 1548 && offsetof(DoShellHookState, session) == 24, "header ABI");
static_assert(offsetof(DoShellHookState, published) == 36 && offsetof(DoShellHookState, ackSession) == 48, "atomic ABI");
static_assert(offsetof(DoShellHookState, slots) == 88 && sizeof(DoShellHookState) == 10880, "mapping ABI");
