#ifndef BQTJ_BACKGROUND_POINTER_H
#define BQTJ_BACKGROUND_POINTER_H

#include "background_pointer_protocol.h"

/* 每个宿主只有一个Flash实例；短租期坐标仅供本进程Flash的鼠标查询使用。 */
static HWND g_pointer_target;
static POINT g_pointer_client;
static ULONGLONG g_pointer_until;
static SRWLOCK g_pointer_lock = SRWLOCK_INIT;

static HWND background_pointer_screen(POINT *point)
{
    AcquireSRWLockShared(&g_pointer_lock);
    HWND target = g_pointer_target;
    ULONGLONG until = g_pointer_until;
    *point = g_pointer_client;
    ReleaseSRWLockShared(&g_pointer_lock);
    if (!target || GetTickCount64() >= until || !IsWindow(target)) return NULL;
    return ClientToScreen(target, point) ? target : NULL;
}

/* 仅替换Flash导入表，回落仍调用宿主原有系统API；从不调用SetCursorPos或激活窗口。 */
static BOOL WINAPI background_pointer_get_cursor_pos(POINT *point)
{
    if (point && background_pointer_screen(point)) return TRUE;
    return GetCursorPos(point);
}

static HWND WINAPI background_pointer_window_from_point(POINT point)
{
    POINT position;
    HWND target = background_pointer_screen(&position);
    if (target && position.x == point.x && position.y == point.y) return target;
    return WindowFromPoint(point);
}

/* Flash会忽略重复位置；本窗口内先改变一个像素，再交付准确坐标以重新触发悬停。 */
static void background_pointer_begin(HWND target, int x, int y)
{
    // Flash可能从其他线程查询坐标；发送消息前释放锁，避免窗口回调重入时互相等待。
    AcquireSRWLockExclusive(&g_pointer_lock);
    g_pointer_target = target; g_pointer_client.x = x; g_pointer_client.y = y;
    g_pointer_until = GetTickCount64() + BQTJ_BACKGROUND_POINTER_LEASE_MS;
    ReleaseSRWLockExclusive(&g_pointer_lock);
    SendMessageW(target, WM_MOUSEMOVE, 0, MAKELPARAM(x == 949 ? x - 1 : x + 1, y));
    SendMessageW(target, WM_MOUSEMOVE, 0, MAKELPARAM(x, y));
}

/* 点击、走位及释放目标时立即归还鼠标查询，进程意外结束则由租期自动恢复。 */
static void background_pointer_end(void)
{
    AcquireSRWLockExclusive(&g_pointer_lock);
    HWND target = g_pointer_target;
    g_pointer_until = 0; g_pointer_target = NULL;
    ReleaseSRWLockExclusive(&g_pointer_lock);
    if (target && IsWindow(target)) SendMessageW(target, WM_MOUSELEAVE, 0, 0);
}

#endif
