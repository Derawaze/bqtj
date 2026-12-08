#include <windows.h>
#include <stdio.h>
#include "../FlashHost/background_pointer.h"

/* 自有隐藏窗口验证精确坐标、回调重入、租期和清理；不加载用户游戏。 */
static int moves, leaves;
static BOOL callback_ok = TRUE;
static POINT expected;
static LRESULT CALLBACK fixture_proc(HWND window, UINT message, WPARAM word, LPARAM value)
{
    if (message == WM_MOUSEMOVE) {
        POINT point; moves++;
        if (!background_pointer_get_cursor_pos(&point) || point.x != expected.x || point.y != expected.y) callback_ok = FALSE;
    }
    if (message == WM_MOUSELEAVE) leaves++;
    return DefWindowProcW(window, message, word, value);
}

int main(void)
{
    SetProcessDPIAware();
    POINT before, actual; HWND foreground = GetForegroundWindow();
    if (!GetCursorPos(&before)) return 2;
    WNDCLASSW type = {0}; type.lpfnWndProc = fixture_proc; type.hInstance = GetModuleHandleW(NULL);
    type.lpszClassName = L"BqtjBackgroundPointerFixture"; RegisterClassW(&type);
    HWND first = CreateWindowW(type.lpszClassName, L"", WS_POPUP, 20, 20, 950, 600, NULL, NULL, type.hInstance, NULL);
    HWND second = CreateWindowW(type.lpszClassName, L"", WS_POPUP, 80, 80, 950, 600, NULL, NULL, type.hInstance, NULL);
    if (!first || !second) return 3;
    expected.x = 676; expected.y = 444; ClientToScreen(first, &expected);
    background_pointer_begin(first, 676, 444);
    if (!callback_ok || moves != 2 || !background_pointer_get_cursor_pos(&actual)
        || actual.x != expected.x || actual.y != expected.y || background_pointer_window_from_point(actual) != first) return 4;
    POINT other = {actual.x + 1, actual.y};
    if (background_pointer_window_from_point(other) != WindowFromPoint(other)) return 5;
    background_pointer_end();
    if (leaves != 1 || !background_pointer_get_cursor_pos(&actual) || actual.x != before.x || actual.y != before.y) return 6;
    expected.x = 676; expected.y = 444; ClientToScreen(second, &expected);
    background_pointer_begin(second, 676, 444);
    if (!callback_ok || moves != 4 || background_pointer_window_from_point(expected) != second) return 7;
    Sleep(BQTJ_BACKGROUND_POINTER_LEASE_MS + 50);
    if (!background_pointer_get_cursor_pos(&actual) || actual.x != before.x || actual.y != before.y) return 8;
    background_pointer_end();
    DestroyWindow(second); DestroyWindow(first);
    if (!GetCursorPos(&actual) || actual.x != before.x || actual.y != before.y || foreground != GetForegroundWindow()) return 9;
    puts("PASS: local hover coordinates, reentrant callback, target replacement, clear, expiry and unchanged cursor/foreground");
    return 0;
}
