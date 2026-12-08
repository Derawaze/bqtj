#define COBJMACROS
#include <windows.h>
#include <wininet.h>
#include <tlhelp32.h>
#include <ole2.h>
#include <oleauto.h>
#include <exdisp.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>
#include "virtual_clock.h"
#include "login_autofill.h"
#include "background_pointer.h"

/* 部分 MinGW 头文件缺少 IE8 起的该常量；取微软 WinINet 定义值。 */
#ifndef INTERNET_SUPPRESS_COOKIE_PERSIST
#define INTERNET_SUPPRESS_COOKIE_PERSIST 3
#endif

#define WM_HOST_RESIZE (WM_APP + 1)
#define WM_HOST_RELOAD (WM_APP + 2)
#define WM_HOST_SPEED (WM_APP + 3)
#define WM_HOST_SCALE (WM_APP + 4)
#define WM_HOST_SHOW (WM_APP + 5)
#define WM_HOST_CREDENTIAL (WM_APP + 6)
#define WM_HOST_DISPLAY_READY (WM_APP + 7)
#define WM_HOST_LAYOUT (WM_APP + 8)
#define TIMER_FLASH_FIT 92

typedef BOOL (WINAPI *atl_ax_win_init_t)(void);
typedef HRESULT (WINAPI *atl_ax_get_control_t)(HWND, IUnknown **);
typedef BOOL (WINAPI *set_process_dpi_awareness_context_t)(HANDLE);
typedef UINT (WINAPI *get_dpi_for_window_t)(HWND);
typedef DWORD (WINAPI *get_tick_count_t)(void);
typedef BOOL (WINAPI *query_performance_counter_t)(LARGE_INTEGER *);

static HWND g_host_window;
static HWND g_browser_window;
static IWebBrowser2 *g_browser;
static atl_ax_get_control_t g_atl_ax_get_control;
static wchar_t g_page_url[2048];
static int g_requested_zoom_percentage = 100;
static unsigned int g_login_attempts;
static BOOL g_game_flash_mode_pending;
static BOOL g_game_flash_direct;

/* 登录事件不包含 URL、页面文本或输入内容，由托管端再次按固定协议筛选。 */
static void report_login_observation(unsigned int generation, const char *state,
    const char *role, unsigned int evidence, long code)
{
    printf("login-state %u %s %s %u %ld\n", generation, state, role, evidence, code);
    fflush(stdout);
}
static UINT g_pointer_message;
static void update_browser_viewport(void);

/* 导航完成后延迟到消息循环校准，避免在 IE 的 COM 事件调用栈中重入布局。 */
static void schedule_browser_viewport(IDispatch *sender)
{
    IUnknown *source = NULL, *current = NULL;
    IDispatch_QueryInterface(sender, &IID_IUnknown, (void **)&source);
    if (g_browser) IWebBrowser2_QueryInterface(g_browser, &IID_IUnknown, (void **)&current);
    if (source && source == current) PostMessageW(g_host_window, WM_HOST_LAYOUT, 0, 0);
    if (source) IUnknown_Release(source);
    if (current) IUnknown_Release(current);
}

/*
 * 启动阶段上报：宿主在创建浏览器并同步导航前先报 start，父进程因此在
 * IE/Flash 初始化较慢时也能区分“宿主已起来”和“宿主根本没起来”，并据此延长等待。
 */
static void report_stage(const char *stage)
{
    printf("stage %s\n", stage);
    fflush(stdout);
}

static void log_hresult(const char *operation, HRESULT result)
{
    fprintf(stderr, "%s failed (HRESULT=0x%08lx)\n", operation, (unsigned long)result);
    fflush(stderr);
}

/*
 * WPF/WinForms 承载进程使用物理像素；原生子进程若保持 DPI Unaware，
 * Windows 会在 150% 显示缩放下把 950×600 二次放大成 1425×900。
 */
static void configure_dpi_awareness(void)
{
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    set_process_dpi_awareness_context_t set_context = user32 == NULL
        ? NULL
        : (set_process_dpi_awareness_context_t)GetProcAddress(
            user32,
            "SetProcessDpiAwarenessContext");
    if (set_context != NULL)
    {
        /* DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 在 SDK 中定义为 -4。 */
        set_context((HANDLE)(intptr_t)-4);
        return;
    }

    SetProcessDPIAware();
}

static HRESULT navigate_page(void)
{
    VARIANT url;
    VARIANT empty;
    VariantInit(&url);
    VariantInit(&empty);
    V_VT(&url) = VT_BSTR;
    V_BSTR(&url) = SysAllocString(g_page_url);
    if (V_BSTR(&url) == NULL)
    {
        return E_OUTOFMEMORY;
    }

    HRESULT result = IWebBrowser2_Navigate2(
        g_browser,
        &url,
        &empty,
        &empty,
        &empty,
        &empty);
    VariantClear(&url);
    return result;
}

/* v3740aa 把 direct 放进了后备对象，外层实际启动的 Flash 仍是 Window。 */
static BOOL supports_flash_mode_switch(const wchar_t *url)
{
    return login_url_matches(url, L"https://sbai.4399.com/4399swf/upload_swf/ftp15/linxy/20150324/gun/v3740aa.htm")
        || login_url_matches(url, L"https://sda.4399.com/4399swf/upload_swf/ftp15/linxy/20150324/gun/v3740aa.htm");
}

/* MSHTML 把外层 ActiveX 的属性序列化为自己的 PARAM，位置在后备对象之前。
 * 原位重建外层控件，让 Flash 初始化时读取所选模式，同时沿用官方文档和参数。 */
static BOOL prepare_outer_flash_mode(IHTMLElement *element, BOOL direct)
{
    BSTR markup = NULL;
    if (FAILED(IHTMLElement_get_outerHTML(element, &markup)) || !markup) return FALSE;
    static const wchar_t window_param[] = L"<PARAM NAME=\"WMode\" VALUE=\"Window\">";
    static const wchar_t direct_param[] = L"<PARAM NAME=\"WMode\" VALUE=\"Direct\">";
    const wchar_t *previous = direct ? window_param : direct_param;
    const wchar_t *selected = direct ? direct_param : window_param;
    wchar_t *mode = wcsstr(markup, L"<PARAM NAME=\"WMode\" VALUE=\"");
    BOOL inspected = mode != NULL;
    if (mode && wcsncmp(mode, previous, ARRAYSIZE(window_param) - 1) == 0)
    {
        wmemcpy(mode, selected, ARRAYSIZE(window_param) - 1);
        HRESULT result = IHTMLElement_put_outerHTML(element, markup);
        if (FAILED(result)) log_hresult("apply Flash window mode", result);
    }
    SysFreeString(markup);
    return inspected;
}

/* 只处理已知有问题的顶层包装页。控件准备好后，每次导航最多检查一次。 */
static void prepare_game_flash_mode(void)
{
    if (!g_browser || !g_game_flash_mode_pending) return;
    READYSTATE state;
    /* 等包装页读完再取 outerHTML，避免替换仍在解析的对象。 */
    if (FAILED(IWebBrowser2_get_ReadyState(g_browser, &state)) || state < READYSTATE_INTERACTIVE) return;
    IDispatch *dispatch = NULL;
    IHTMLDocument2 *document = NULL;
    IWebBrowser2_get_Document(g_browser, &dispatch);
    if (!dispatch) return;
    IDispatch_QueryInterface(dispatch, &IID_IHTMLDocument2, (void **)&document);
    IDispatch_Release(dispatch);
    if (!document) return;

    BSTR url = NULL;
    IHTMLDocument2_get_URL(document, &url);
    if (supports_flash_mode_switch(url))
    {
        IHTMLDocument3 *doc3 = NULL;
        IHTMLDocument2_QueryInterface(document, &IID_IHTMLDocument3, (void **)&doc3);
        if (doc3)
        {
            IHTMLElement *element = NULL;
            BSTR id = SysAllocString(L"flashgame");
            IHTMLDocument3_getElementById(doc3, id, &element);
            SysFreeString(id);
            if (element)
            {
                /* 改 DOM 会触发浏览器事件，先清标记，未解析到控件时才继续等。 */
                g_game_flash_mode_pending = FALSE;
                g_game_flash_mode_pending = !prepare_outer_flash_mode(element, g_game_flash_direct);
                IHTMLElement_Release(element);
            }
            IHTMLDocument3_Release(doc3);
        }
    }
    SysFreeString(url);
    IHTMLDocument2_Release(document);
}

/* 停止旧导航并关闭 OLE 实例，刷新时不让旧 Flash 下载与新页面同时占用资源。 */
static void destroy_browser(void)
{
    background_pointer_end();
    if (g_host_window) KillTimer(g_host_window, TIMER_FLASH_FIT);
    detach_login_events();
    if (g_browser != NULL)
    {
        IWebBrowser2_Stop(g_browser);
        IOleObject *object = NULL;
        if (SUCCEEDED(IWebBrowser2_QueryInterface(g_browser, &IID_IOleObject, (void **)&object)))
        {
            IOleObject_Close(object, OLECLOSE_NOSAVE);
            IOleObject_Release(object);
        }
        IWebBrowser2_Release(g_browser);
        g_browser = NULL;
    }
    if (g_browser_window != NULL)
    {
        ShowWindow(g_browser_window, SW_HIDE);
        DestroyWindow(g_browser_window);
        g_browser_window = NULL;
    }
}

/* 重建浏览器控件可清除旧 Flash/IE 实例的加载状态，保留进程内登录态。 */
static HRESULT recreate_browser(void)
{
    destroy_browser();
    g_login_done = FALSE;
    g_login_attempts = 0;
    login_observation_reset();
    if (g_host_window) SetTimer(g_host_window, 91, 500, NULL);

    RECT bounds;
    GetClientRect(g_host_window, &bounds);
    g_browser_window = CreateWindowExW(
        0,
        L"AtlAxWin",
        L"Shell.Explorer.2",
        /* 浏览器在后台加载；收到 show 命令前，由原生宿主的黑色背景承接画面。 */
        WS_CHILD,
        0,
        0,
        bounds.right,
        bounds.bottom,
        g_host_window,
        NULL,
        GetModuleHandleW(NULL),
        NULL);
    if (g_browser_window == NULL)
    {
        return HRESULT_FROM_WIN32(GetLastError());
    }

    IUnknown *unknown = NULL;
    HRESULT result = g_atl_ax_get_control(g_browser_window, &unknown);
    if (SUCCEEDED(result))
    {
        result = IUnknown_QueryInterface(unknown, &IID_IWebBrowser2, (void **)&g_browser);
        IUnknown_Release(unknown);
    }
    if (FAILED(result) || g_browser == NULL)
    {
        return FAILED(result) ? result : E_NOINTERFACE;
    }

    IWebBrowser2_put_Silent(g_browser, VARIANT_TRUE);
    g_document_complete_callback = schedule_browser_viewport;
    attach_login_events(g_browser);
    update_browser_viewport();
    return navigate_page();
}

/* 读取当前文档的真实倍率；IE 导航和页面脚本都能改变倍率，不能用上次成功值作缓存。 */
static void apply_page_zoom(void)
{
    if (g_browser == NULL)
    {
        return;
    }

    VARIANT zoom;
    VariantInit(&zoom);
    V_VT(&zoom) = VT_I4;
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    get_dpi_for_window_t get_dpi_for_window = user32 == NULL
        ? NULL
        : (get_dpi_for_window_t)GetProcAddress(user32, "GetDpiForWindow");
    UINT dpi = get_dpi_for_window == NULL ? 96 : get_dpi_for_window(g_host_window);
    if (dpi == 0)
    {
        dpi = 96;
    }

    /* IE 会按 DPI 缩小旧版 Flash HWND；用等比例光学缩放抵消该虚拟化。 */
    V_I4(&zoom) = (g_requested_zoom_percentage * (int)dpi + 48) / 96;
    VARIANT actual;
    VariantInit(&actual);
    HRESULT result = IWebBrowser2_ExecWB(g_browser, OLECMDID_OPTICAL_ZOOM,
        OLECMDEXECOPT_DONTPROMPTUSER, NULL, &actual);
    BOOL unchanged = SUCCEEDED(result) && V_VT(&actual) == VT_I4 && V_I4(&actual) == V_I4(&zoom);
    VariantClear(&actual);
    if (unchanged) return; /* 倍率未变时仅查询，避免重复写入造成闪帧。 */
    IWebBrowser2_ExecWB(
        g_browser,
        OLECMDID_OPTICAL_ZOOM,
        OLECMDEXECOPT_DONTPROMPTUSER,
        &zoom,
        NULL);
}

/* SWF可将Stage设为NoScale/左上对齐，光学缩放只扩大控件而不放大游戏。
 * 仅当属性不符合等比居中时修正；不调用Zoom方法、不重载游戏。 */
static void ensure_flash_fit_property(IDispatch *flash, wchar_t *name)
{
    DISPID member, put = DISPID_PROPERTYPUT;
    if (FAILED(IDispatch_GetIDsOfNames(flash, &IID_NULL, &name, 1, LOCALE_USER_DEFAULT, &member))) return;
    VARIANT value; VariantInit(&value);
    DISPPARAMS read = {0};
    HRESULT hr = IDispatch_Invoke(flash, member, &IID_NULL, LOCALE_USER_DEFAULT,
        DISPATCH_PROPERTYGET, &read, &value, NULL, NULL);
    BOOL already_fit = SUCCEEDED(hr) && SUCCEEDED(VariantChangeType(&value, &value, 0, VT_I4)) && V_I4(&value) == 0;
    VariantClear(&value);
    if (already_fit) return;
    V_VT(&value) = VT_I4; V_I4(&value) = 0;
    DISPPARAMS write = {&value, &put, 1, 1};
    IDispatch_Invoke(flash, member, &IID_NULL, LOCALE_USER_DEFAULT,
        DISPATCH_PROPERTYPUT, &write, NULL, NULL, NULL);
}

/* 每次从当前文档查找控件，避免刷新后持有旧Flash对象；尚未创建时直接返回。 */
static void fit_flash_content(void)
{
    if (!g_browser) return;
    IDispatch *dispatch = NULL, *flash = NULL;
    IHTMLDocument3 *document = NULL;
    IHTMLElement *element = NULL;
    IHTMLObjectElement *object = NULL;
    IWebBrowser2_get_Document(g_browser, &dispatch);
    if (dispatch) IDispatch_QueryInterface(dispatch, &IID_IHTMLDocument3, (void **)&document);
    BSTR id = SysAllocString(L"flashgame");
    if (document && id) IHTMLDocument3_getElementById(document, id, &element);
    if (element) IHTMLElement_QueryInterface(element, &IID_IHTMLObjectElement, (void **)&object);
    if (object) IHTMLObjectElement_get_object(object, &flash);
    if (flash) {
        ensure_flash_fit_property(flash, L"ScaleMode"); /* 0=ShowAll，保留游戏比例。 */
        ensure_flash_fit_property(flash, L"AlignMode"); /* 0=居中，剩余空间留黑边。 */
        IDispatch_Release(flash);
    }
    SysFreeString(id);
    if (object) IHTMLObjectElement_Release(object);
    if (element) IHTMLElement_Release(element);
    if (document) IHTMLDocument3_Release(document);
    if (dispatch) IDispatch_Release(dispatch);
}

/* 原生客户区是唯一布局依据：最大化、全屏、还原和跨 DPI resize 共用这条路径。
 * IE 光学缩放只接受整数百分比，先向下量化再居中，避免四舍五入裁掉游戏边缘。 */
static void update_browser_viewport(void)
{
    if (!g_host_window || !g_browser_window) return;
    RECT bounds; GetClientRect(g_host_window, &bounds);
    int width = bounds.right, height = bounds.bottom;
    if (width <= 0 || height <= 0) return;
    int zoom = min(width * 100 / 950, height * 100 / 600);
    g_requested_zoom_percentage = max(1, min(1000, zoom));
    int game_width = (950 * g_requested_zoom_percentage + 99) / 100;
    int game_height = (600 * g_requested_zoom_percentage + 99) / 100;
    MoveWindow(g_browser_window, (width - game_width) / 2, (height - game_height) / 2,
        game_width, game_height, TRUE);
    apply_page_zoom();
    fit_flash_content();
    InvalidateRect(g_host_window, NULL, TRUE);
}

/* 区分页面/Flash 就绪与固定等待：登录页可直接显示，Flash 存在时检查其 ReadyState。
 * 外部资源长期不就绪由 WPF 的有界等待兜底，不无限遮住错误页或验证码。 */
static BOOL is_display_ready(void)
{
    READYSTATE state = READYSTATE_UNINITIALIZED;
    if (!g_browser || FAILED(IWebBrowser2_get_ReadyState(g_browser, &state)) || state < READYSTATE_INTERACTIVE) return FALSE;
    prepare_game_flash_mode();
    IDispatch *dispatch = NULL, *flash = NULL;
    IHTMLDocument3 *document = NULL;
    IHTMLElement *element = NULL;
    IHTMLObjectElement *object = NULL;
    IWebBrowser2_get_Document(g_browser, &dispatch);
    if (dispatch) IDispatch_QueryInterface(dispatch, &IID_IHTMLDocument3, (void **)&document);
    BSTR id = SysAllocString(L"flashgame");
    if (document) IHTMLDocument3_getElementById(document, id, &element);
    BOOL ready = document && !element;
    if (element) IHTMLElement_QueryInterface(element, &IID_IHTMLObjectElement, (void **)&object);
    if (object) IHTMLObjectElement_get_object(object, &flash);
    if (flash)
    {
        LPOLESTR name = L"ReadyState"; DISPID member;
        VARIANT result; VariantInit(&result); DISPPARAMS arguments = {0};
        if (SUCCEEDED(IDispatch_GetIDsOfNames(flash, &IID_NULL, &name, 1, LOCALE_USER_DEFAULT, &member))
            && SUCCEEDED(IDispatch_Invoke(flash, member, &IID_NULL, LOCALE_USER_DEFAULT,
                DISPATCH_PROPERTYGET, &arguments, &result, NULL, NULL))
            && SUCCEEDED(VariantChangeType(&result, &result, 0, VT_I4))) ready = V_I4(&result) == 4;
        VariantClear(&result);
    }
    SysFreeString(id);
    if (flash) IDispatch_Release(flash);
    if (object) IHTMLObjectElement_Release(object);
    if (element) IHTMLElement_Release(element);
    if (document) IHTMLDocument3_Release(document);
    if (dispatch) IDispatch_Release(dispatch);
    return ready;
}

/* 只替换Flash自身的计时和鼠标查询导入；不改系统DLL或其他进程。 */
static BOOL patch_flash_imports(HMODULE target_module, unsigned int *matched_imports)
{
    if (target_module == NULL)
    {
        return TRUE;
    }

    BYTE *base = (BYTE *)target_module;
    IMAGE_DOS_HEADER *dos_header = (IMAGE_DOS_HEADER *)base;
    if (dos_header->e_magic != IMAGE_DOS_SIGNATURE)
    {
        return FALSE;
    }

    IMAGE_NT_HEADERS *nt_headers = (IMAGE_NT_HEADERS *)(base + dos_header->e_lfanew);
    if (nt_headers->Signature != IMAGE_NT_SIGNATURE)
    {
        return FALSE;
    }

    IMAGE_DATA_DIRECTORY import_directory =
        nt_headers->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (import_directory.VirtualAddress == 0)
    {
        return TRUE;
    }

    IMAGE_IMPORT_DESCRIPTOR *descriptor =
        (IMAGE_IMPORT_DESCRIPTOR *)(base + import_directory.VirtualAddress);
    for (; descriptor->Name != 0; descriptor++)
    {
        if (descriptor->OriginalFirstThunk == 0 || descriptor->FirstThunk == 0)
        {
            continue;
        }

        IMAGE_THUNK_DATA *name_thunk =
            (IMAGE_THUNK_DATA *)(base + descriptor->OriginalFirstThunk);
        IMAGE_THUNK_DATA *address_thunk =
            (IMAGE_THUNK_DATA *)(base + descriptor->FirstThunk);
        for (; name_thunk->u1.AddressOfData != 0; name_thunk++, address_thunk++)
        {
            if (IMAGE_SNAP_BY_ORDINAL(name_thunk->u1.Ordinal))
            {
                continue;
            }

            IMAGE_IMPORT_BY_NAME *import =
                (IMAGE_IMPORT_BY_NAME *)(base + name_thunk->u1.AddressOfData);
            FARPROC replacement = NULL;
            BOOL timer_import = TRUE;
            if (strcmp((const char *)import->Name, "GetTickCount") == 0
                || strcmp((const char *)import->Name, "timeGetTime") == 0)
            {
                replacement = (FARPROC)virtual_clock_get_tick_count;
            }
            else if (strcmp((const char *)import->Name, "QueryPerformanceCounter") == 0)
            {
                replacement = (FARPROC)virtual_clock_query_performance_counter;
            }
            else if (strcmp((const char *)import->Name, "GetCursorPos") == 0)
            {
                replacement = (FARPROC)background_pointer_get_cursor_pos;
                timer_import = FALSE;
            }
            else if (strcmp((const char *)import->Name, "WindowFromPoint") == 0)
            {
                replacement = (FARPROC)(uintptr_t)background_pointer_window_from_point;
                timer_import = FALSE;
            }

            if (replacement == NULL)
            {
                continue;
            }

            if (timer_import) (*matched_imports)++;
            if (address_thunk->u1.Function == (DWORD_PTR)replacement)
            {
                continue;
            }

            DWORD old_protection;
            if (!VirtualProtect(
                    &address_thunk->u1.Function,
                    sizeof(address_thunk->u1.Function),
                    PAGE_READWRITE,
                    &old_protection))
            {
                return FALSE;
            }

            address_thunk->u1.Function = (DWORD_PTR)replacement;
            DWORD ignored;
            VirtualProtect(
                &address_thunk->u1.Function,
                sizeof(address_thunk->u1.Function),
                old_protection,
                &ignored);
        }
    }

    return TRUE;
}

/* 只改写 Flash ActiveX 本体；改写系统 DLL 会让底层计时调用递归并导致栈溢出。 */
static BOOL is_flash_runtime_module(HMODULE module)
{
    wchar_t path[MAX_PATH];
    DWORD length = GetModuleFileNameW(module, path, ARRAYSIZE(path));
    if (length == 0 || length >= ARRAYSIZE(path))
    {
        return FALSE;
    }

    const wchar_t *file_name = wcsrchr(path, L'\\');
    file_name = file_name == NULL ? path : file_name + 1;
    return _wcsnicmp(file_name, L"Flash", 5) == 0
        && wcsstr(file_name, L".ocx") != NULL;
}

/* Flash ActiveX 会随浏览器页面动态载入，因此每次切换倍率都重新扫描当前模块。 */
static BOOL patch_loaded_flash_imports(void)
{
    HANDLE snapshot = CreateToolhelp32Snapshot(
        TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32,
        GetCurrentProcessId());
    if (snapshot == INVALID_HANDLE_VALUE)
    {
        return FALSE;
    }

    BOOL succeeded = TRUE;
    unsigned int matched_imports = 0;
    MODULEENTRY32W module;
    ZeroMemory(&module, sizeof(module));
    module.dwSize = sizeof(module);
    if (Module32FirstW(snapshot, &module))
    {
        do
        {
            if (is_flash_runtime_module(module.hModule)
                && !patch_flash_imports(module.hModule, &matched_imports))
            {
                succeeded = FALSE;
                break;
            }
        }
        while (Module32NextW(snapshot, &module));
    }
    else
    {
        succeeded = FALSE;
    }

    CloseHandle(snapshot);
    if (succeeded && matched_imports == 0)
    {
        SetLastError(ERROR_PROC_NOT_FOUND);
        return FALSE;
    }

    return succeeded;
}

static BOOL apply_speed(float speed)
{
    if (!virtual_clock_set_speed((double)speed))
    {
        return FALSE;
    }
    return patch_loaded_flash_imports();
}

/*
 * 使用系统管道读取命令，不能用 fgets(stdin)：它在阻塞期间持有 CRT 流锁，
 * IE/Flash 若在 UI 线程调用 fflush(NULL)，就会等输入而冻结整个嵌入窗口。
 * 超长命令整行丢弃，避免截断后的前缀被当成有效控制命令执行。
 */
static BOOL read_command_line(char *line, size_t capacity)
{
    HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
    size_t length = 0;
    BOOL overflow = FALSE;
    char character;
    DWORD received;
    while (ReadFile(input, &character, 1, &received, NULL) && received == 1)
    {
        if (character == '\n')
        {
            if (overflow)
            {
                length = 0;
                overflow = FALSE;
                continue;
            }
            line[length] = '\0';
            return TRUE;
        }
        if (character == '\r') continue;
        if (length + 1 < capacity && !overflow)
            line[length++] = character;
        else
            overflow = TRUE;
    }
    return FALSE;
}

/* 回执一次性写入 stdout；编号供 WPF 丢弃超时旧请求，零编号沿用离线探针的旧协议。 */
static void report_reply(unsigned int request_id, const char *reply)
{
    if (request_id) printf("reply %u %s\n", request_id, reply);
    else printf("%s\n", reply);
    fflush(stdout);
}

static DWORD WINAPI command_reader(void *unused)
{
    (void)unused;
    char line[8192];
    while (read_command_line(line, sizeof(line)))
    {
        unsigned int request_id = 0;
        int command_offset = 0;
        char *command = line;
        /* 父进程只给需回执的命令加编号；凭据和 resize 保持原来的单向格式。 */
        if (sscanf(line, "request %u %n", &request_id, &command_offset) == 1 && command_offset > 0)
            command = line + command_offset;
        unsigned int width;
        unsigned int height;
        float speed;
        if (strncmp(command, "credential ", 11) == 0)
        {
            /* 当前进程继承的父子管道传输，不使用命令行、环境变量或网页 URL。 */
            SendMessageW(g_host_window, WM_HOST_CREDENTIAL, 0, (LPARAM)(command + 11));
            SecureZeroMemory(line, sizeof(line));
        }
        else if (sscanf(command, "resize %u %u", &width, &height) == 2)
        {
            /* 同步完成尺寸调整，避免 show 命令越过队列而暴露尚未铺满的画面。 */
            SendMessageW(g_host_window, WM_HOST_RESIZE, width, height);
        }
        else if (sscanf(command, "speed %f", &speed) == 1)
        {
            union
            {
                float value;
                LPARAM bits;
            } argument;
            argument.bits = 0;
            argument.value = speed;
            PostMessageW(g_host_window, WM_HOST_SPEED, request_id, argument.bits);
        }
        else if (strcmp(command, "reload") == 0 || strcmp(command, "reload-direct") == 0)
        {
            /* 3D 使用独立回执，旧宿主不能把普通刷新误报成模式已切换。 */
            BOOL direct = strcmp(command, "reload-direct") == 0;
            LRESULT reload_result = SendMessageW(g_host_window, WM_HOST_RELOAD, direct, 0);
            report_reply(request_id, reload_result ? (direct ? "reload-direct-ok" : "reload-ok") : "reload-error");
        }
        else if (sscanf(command, "scale %u", &width) == 1)
        {
            SendMessageW(g_host_window, WM_HOST_SCALE, width, 0);
        }
        else if (strcmp(command, "display-ready") == 0)
        {
            LRESULT ready = SendMessageW(g_host_window, WM_HOST_DISPLAY_READY, 0, 0);
            report_reply(request_id, ready ? "display-ready" : "display-pending");
        }
        else if (strncmp(command, "show", 4) == 0)
        {
            LRESULT show_result = SendMessageW(g_host_window, WM_HOST_SHOW, 0, 0);
            report_reply(request_id, show_result != 0 ? "show-ok" : "show-error");
        }
        else if (strncmp(command, "exit", 4) == 0)
        {
            PostMessageW(g_host_window, WM_CLOSE, 0, 0);
            break;
        }
    }

    PostMessageW(g_host_window, WM_CLOSE, 0, 0);
    return 0;
}

static LRESULT CALLBACK host_window_proc(HWND window, UINT message, WPARAM word, LPARAM value)
{
    if (g_pointer_message && message == g_pointer_message)
    {
        if (!word) { background_pointer_end(); return 1; }
        HWND target = (HWND)word;
        DWORD owner = 0; wchar_t name[128];
        GetWindowThreadProcessId(target, &owner);
        if (owner != GetCurrentProcessId() || !IsChild(window, target)
            || !GetClassNameW(target, name, ARRAYSIZE(name)) || wcscmp(name, L"MacromediaFlashPlayerActiveX")) return 0;
        int x = (short)LOWORD(value), y = (short)HIWORD(value);
        if (x < 0 || y < 0 || x >= 950 || y >= 600 || !patch_loaded_flash_imports()) return 0;
        background_pointer_begin(target, x, y);
        return 1;
    }
    switch (message)
    {
        case WM_TIMER:
            if (word == 91)
            {
                prepare_game_flash_mode();
                if (g_browser && login_tick(g_browser)) KillTimer(window, 91);
                else if (++g_login_attempts >= 120)
                {
                    login_observation_timeout();
                    KillTimer(window, 91);
                }
            }
            /* ReadyState/DocumentComplete 不涵盖后续 SWF 初始化；它仍可把 Stage 改回 NoScale。
             * 只检查当前 Flash 属性并按需纠正，不周期重写 IE 倍率或移动窗口，避免闪帧。 */
            if (word == TIMER_FLASH_FIT) fit_flash_content();
            return 0;
        case WM_HOST_CREDENTIAL:
        {
            char *username = (char *)value;
            char *password = strchr(username, ':');
            SecureZeroMemory(g_login_username, sizeof(g_login_username));
            SecureZeroMemory(g_login_password, sizeof(g_login_password));
            if (password)
            {
                *password++ = 0;
                if (!decode_login_hex(username, g_login_username, 257)
                    || !decode_login_hex(password, g_login_password, 1025))
                {
                    SecureZeroMemory(g_login_username, sizeof(g_login_username));
                    SecureZeroMemory(g_login_password, sizeof(g_login_password));
                }
            }
            g_login_done = FALSE;
            g_login_attempts = 0;
            login_observation_reset();
            SetTimer(window, 91, 500, NULL);
            return 0;
        }
        case WM_SIZE:
        case WM_HOST_LAYOUT:
            if (message == WM_HOST_LAYOUT) prepare_game_flash_mode();
            update_browser_viewport();
            return 0;

        case WM_HOST_RESIZE:
        {
            RECT bounds; GetClientRect(window, &bounds);
            /* 同尺寸不会产生 WM_SIZE；仍需校准导航后的新文档或重设的 Flash 属性。 */
            if (bounds.right == (int)word && bounds.bottom == (int)value)
                update_browser_viewport();
            else
                MoveWindow(window, 0, 0, (int)word, (int)value, TRUE);
            return 0;
        }

        case WM_HOST_RELOAD:
            if (g_atl_ax_get_control != NULL)
            {
                BOOL supported = supports_flash_mode_switch(g_page_url);
                if (word && !supported) return 0;
                g_game_flash_direct = word != 0;
                g_game_flash_mode_pending = supported;
                HRESULT result = recreate_browser();
                if (FAILED(result))
                {
                    log_hresult("recreate browser for reload", result);
                }
                return SUCCEEDED(result) ? 1 : 0;
            }
            return 0;

        case WM_HOST_SHOW:
            if (g_browser_window != NULL && g_browser != NULL)
            {
                update_browser_viewport();
                ShowWindow(g_browser_window, SW_SHOW);
                UpdateWindow(g_browser_window);
                /* 显示后每 500ms 维护等比居中；刷新/退出在 destroy_browser 中停止，旧 COM 引用不跨轮保留。 */
                SetTimer(window, TIMER_FLASH_FIT, 500, NULL);
                /* 加载层此时仍隐藏父 HwndHost，IsWindowVisible 会连父窗口一起判断。
                 * 回执只确认子窗口已准备显示，WPF 收到后再揭开父窗口。 */
                return (GetWindowLongPtrW(g_browser_window, GWL_STYLE) & WS_VISIBLE) ? 1 : 0;
            }
            return 0;

        case WM_HOST_DISPLAY_READY:
            return is_display_ready();

        case WM_HOST_SCALE:
            if (word >= 1 && word <= 1000)
            {
                /* 保留旧管道命令兼容性；尺寸档位由 WPF 调整窗口，实际倍率统一按客户区计算。 */
                update_browser_viewport();
            }
            return 0;

        case WM_DPICHANGED:
            /* 仅在系统确认 DPI 变化时重应用光学缩放，避免周期调用触发 Flash 蓝闪。 */
            update_browser_viewport();
            return 0;

#ifdef WM_DPICHANGED_AFTERPARENT
        case WM_DPICHANGED_AFTERPARENT:
            /* 子窗口跟随 WPF 父窗口跨屏后会收到该消息。 */
            update_browser_viewport();
            return 0;
#endif

        case WM_HOST_SPEED:
        {
            union
            {
                float speed;
                LPARAM bits;
            } argument;
            argument.bits = value;
            if (!apply_speed(argument.speed))
            {
                fprintf(stderr, "apply speed failed (win32=%lu)\n", GetLastError());
                char reply[64];
                snprintf(reply, sizeof(reply), "speed-error %lu", GetLastError());
                report_reply((unsigned int)word, reply);
            }
            else
            {
                report_reply((unsigned int)word, "speed-ok");
            }
            return 0;
        }

        case WM_DESTROY:
            PostQuitMessage(0);
            return 0;
    }

    return DefWindowProcW(window, message, word, value);
}

static const wchar_t *read_argument(int argc, wchar_t **argv, const wchar_t *name)
{
    for (int index = 1; index < argc - 1; index++)
    {
        if (_wcsicmp(argv[index], name) == 0)
        {
            return argv[index + 1];
        }
    }

    return NULL;
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE previous, PWSTR command_line, int show_command)
{
    (void)previous;
    (void)command_line;
    (void)show_command;
    g_login_auto_submit = TRUE;
    g_login_observer = report_login_observation;

    configure_dpi_awareness();
    g_pointer_message = RegisterWindowMessageW(BQTJ_BACKGROUND_POINTER_MESSAGE);

    int argc = 0;
    wchar_t **argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    const wchar_t *parent_text = read_argument(argc, argv, L"--parent");
    const wchar_t *page = read_argument(argc, argv, L"--page");
    if (parent_text == NULL || page == NULL)
    {
        return 2;
    }

    HWND parent = (HWND)(uintptr_t)_wcstoui64(parent_text, NULL, 10);
    if (parent == NULL || !IsWindow(parent))
    {
        return 3;
    }

    wcsncpy(g_page_url, page, ARRAYSIZE(g_page_url) - 1);
    /* v3740aa 新窗口默认启用 Stage3D；后续刷新由当前窗口的选择决定。 */
    g_game_flash_direct = supports_flash_mode_switch(g_page_url);
    g_game_flash_mode_pending = g_game_flash_direct;
    /* 父窗口有效即视为宿主已经起来：先报启动阶段，再进入耗时的 IE/Flash 初始化。 */
    report_stage("start");
    /*
     * 每个账号宿主只使用进程内 Cookie，不继承或覆盖当前用户已保存的登录态。
     * 必须在首次创建 IE/Flash 前设置且仅设置一次；刷新不能再次设置，否则会丢失会话。
     * 初始化失败直接停止，不能退回共享 Cookie 的普通模式。
     */
    DWORD cookie_behavior = INTERNET_SUPPRESS_COOKIE_PERSIST;
    if (!InternetSetOptionW(NULL, INTERNET_OPTION_SUPPRESS_BEHAVIOR,
            &cookie_behavior, sizeof(cookie_behavior)))
    {
        fprintf(stderr, "session cookie isolation initialization failed (win32=%lu)\n", GetLastError());
        fflush(stderr);
        LocalFree(argv);
        return 9;
    }
    HRESULT result = OleInitialize(NULL);
    if (FAILED(result))
    {
        log_hresult("OleInitialize", result);
        return 4;
    }

    HMODULE atl = LoadLibraryW(L"atl.dll");
    atl_ax_win_init_t atl_ax_win_init = atl == NULL
        ? NULL
        : (atl_ax_win_init_t)GetProcAddress(atl, "AtlAxWinInit");
    g_atl_ax_get_control = atl == NULL
        ? NULL
        : (atl_ax_get_control_t)GetProcAddress(atl, "AtlAxGetControl");
    if (atl_ax_win_init == NULL || g_atl_ax_get_control == NULL || !atl_ax_win_init())
    {
        fprintf(stderr, "ATL ActiveX host initialization failed (win32=%lu)\n", GetLastError());
        OleUninitialize();
        return 5;
    }

    WNDCLASSW window_class;
    ZeroMemory(&window_class, sizeof(window_class));
    window_class.lpfnWndProc = host_window_proc;
    window_class.hInstance = instance;
    window_class.lpszClassName = L"BqtjNativeFlashHost";
    window_class.hCursor = LoadCursorW(NULL, IDC_ARROW);
    window_class.hbrBackground = (HBRUSH)GetStockObject(BLACK_BRUSH);
    if (!RegisterClassW(&window_class))
    {
        return 6;
    }

    RECT bounds;
    GetClientRect(parent, &bounds);
    g_host_window = CreateWindowExW(
        0,
        window_class.lpszClassName,
        L"",
        /* 宿主始终可见并绘制黑底；Flash 浏览器子窗口单独延迟显示。 */
        WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
        0,
        0,
        bounds.right,
        bounds.bottom,
        parent,
        NULL,
        instance,
        NULL);
    if (g_host_window == NULL)
    {
        return 7;
    }

    report_stage("create-browser");
    result = recreate_browser();
    if (FAILED(result))
    {
        log_hresult("create browser and navigate game page", result);
        DestroyWindow(g_host_window);
        return 8;
    }

    printf("ready\n");
    fflush(stdout);

    HANDLE reader = CreateThread(NULL, 0, command_reader, NULL, 0, NULL);
    MSG message;
    while (GetMessageW(&message, NULL, 0, 0) > 0)
    {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }

    if (reader != NULL)
    {
        CancelSynchronousIo(reader);
        WaitForSingleObject(reader, 1000);
        CloseHandle(reader);
    }
    virtual_clock_set_speed(1.0);
    detach_login_events();
    SecureZeroMemory(g_login_username, sizeof(g_login_username));
    SecureZeroMemory(g_login_password, sizeof(g_login_password));
    destroy_browser();
    if (g_host_window != NULL && IsWindow(g_host_window))
    {
        DestroyWindow(g_host_window);
    }
    if (atl != NULL)
    {
        FreeLibrary(atl);
    }
    LocalFree(argv);
    OleUninitialize();
    return 0;
}
