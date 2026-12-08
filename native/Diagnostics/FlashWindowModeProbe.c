/* 用本机 32 位 Flash 和合成包装页核对实际激活控件的渲染模式。 */
#define main startup_zoom_probe_main
#include "StartupZoomProbe.c"
#undef main

static IHTMLElement *find_fixture(IHTMLDocument2 *document)
{
    IHTMLDocument3 *doc3 = NULL;
    IHTMLElement *element = NULL;
    IHTMLDocument2_QueryInterface(document, &IID_IHTMLDocument3, (void **)&doc3);
    BSTR id = SysAllocString(L"flashgame");
    if (doc3) {
        IHTMLDocument3_getElementById(doc3, id, &element);
        IHTMLDocument3_Release(doc3);
    }
    SysFreeString(id);
    return element;
}

/* 读取实际 ActiveX 属性，避免误把后备对象上的 PARAM 当成生效值。 */
static IDispatch *fixture_flash(IHTMLElement *element)
{
    IHTMLObjectElement *object = NULL;
    IDispatch *flash = NULL;
    if (element) IHTMLElement_QueryInterface(element, &IID_IHTMLObjectElement, (void **)&object);
    if (object) {
        IHTMLObjectElement_get_object(object, &flash);
        IHTMLObjectElement_Release(object);
    }
    return flash;
}

static BOOL check_text_property(IDispatch *flash, LPOLESTR name, LPCWSTR expected)
{
    DISPID member;
    VARIANT value; VariantInit(&value);
    DISPPARAMS none = {0};
    if (flash && SUCCEEDED(IDispatch_GetIDsOfNames(flash, &IID_NULL, &name, 1, LOCALE_USER_DEFAULT, &member)))
        IDispatch_Invoke(flash, member, &IID_NULL, LOCALE_USER_DEFAULT, DISPATCH_PROPERTYGET, &none, &value, NULL, NULL);
    LPCWSTR actual = V_VT(&value) == VT_BSTR ? V_BSTR(&value) : NULL;
    BOOL ok = actual && _wcsicmp(actual, expected) == 0;
    printf("%ls expected=%ls actual=%ls %s\n", name, expected, actual ? actual : L"<none>", ok ? "PASS" : "FAIL");
    VariantClear(&value);
    return ok;
}

/* 只比较夹具中心的合成红色。后台分支使用 Maa 脚本组件当前的 PrintWindow 参数。 */
static COLORREF read_fixture_center(HWND window, BOOL background)
{
    if (!window) return CLR_INVALID;
    HDC screen = GetDC(window);
    if (!screen) return CLR_INVALID;
    COLORREF color;
    if (background)
    {
        HDC copy = CreateCompatibleDC(screen);
        HBITMAP bitmap = CreateCompatibleBitmap(screen, 950, 600);
        HGDIOBJ previous = SelectObject(copy, bitmap);
        const UINT render_full_content = 2; /* MinGW SDK 不一定声明 PW_RENDERFULLCONTENT。 */
        color = PrintWindow(window, copy, PW_CLIENTONLY | render_full_content) ? GetPixel(copy, 475, 300) : CLR_INVALID;
        SelectObject(copy, previous);
        DeleteObject(bitmap);
        DeleteDC(copy);
    }
    else color = GetPixel(screen, 475, 300);
    ReleaseDC(window, screen);
    return color;
}

/* 重现官方页面外层默认 Window、内层配置 Direct 的结构。 */
static BOOL check_nested_fixture(void)
{
    if (FAILED(recreate_browser()) || !wait_document()) return FALSE;
    IDispatch *dispatch = NULL;
    IHTMLDocument2 *document = NULL;
    IWebBrowser2_get_Document(g_browser, &dispatch);
    if (dispatch) IDispatch_QueryInterface(dispatch, &IID_IHTMLDocument2, (void **)&document);
    if (dispatch) IDispatch_Release(dispatch);
    if (!document) return FALSE;

    BSTR markup = SysAllocString(L"<div><object id=flashgame classid='clsid:D27CDB6E-AE6D-11cf-96B8-444553540000' width=950 height=600>"
        L"<param name=FlashVars value='fixture=preserved'><param name=allowScriptAccess value=always>"
        L"<object id=flashgame classid='clsid:D27CDB6E-AE6D-11cf-96B8-444553540000'><param name=wmode value=direct></object>"
        L"<param name=quality value=high></object></div>");
    SAFEARRAY *array = SafeArrayCreateVector(VT_VARIANT, 0, 1);
    LONG index = 0;
    VARIANT argument; VariantInit(&argument); V_VT(&argument) = VT_BSTR; V_BSTR(&argument) = markup;
    SafeArrayPutElement(array, &index, &argument);
    IHTMLDocument2_write(document, array);
    IHTMLDocument2_close(document);
    SafeArrayDestroy(array);
    VariantClear(&argument);
    ShowWindow(g_browser_window, SW_SHOWNA);
    pump_for(250);

    IHTMLElement *element = find_fixture(document);
    IDispatch *flash = fixture_flash(element);
    wchar_t movie[MAX_PATH] = L"";
    BOOL loaded = flash && load_render_fixture(flash, movie);
    BOOL before = check_text_property(flash, L"WMode", L"window") && loaded && check_render(950, 600);
    HWND target = NULL;
    EnumChildWindows(g_host_window, find_flash_window, (LPARAM)&target);
    COLORREF baseline = read_fixture_center(target, TRUE);
    printf("window background center=0x%08lx\n", (unsigned long)baseline);
    before = before && baseline == RGB(255, 0, 0);
    if (flash) IDispatch_Release(flash);
    BOOL rebuilt = element && prepare_outer_flash_mode(element, TRUE);
    if (element) IHTMLElement_Release(element);
    pump_for(500);

    element = find_fixture(document);
    flash = fixture_flash(element);
    BOOL after = check_text_property(flash, L"WMode", L"direct");
    after = check_text_property(flash, L"FlashVars", L"fixture=preserved") && after;
    after = check_text_property(flash, L"AllowScriptAccess", L"always") && after;
    after = check_text_property(flash, L"Movie", movie) && after;
    target = NULL;
    EnumChildWindows(g_host_window, find_flash_window, (LPARAM)&target);
    COLORREF visible = read_fixture_center(target, FALSE), background = read_fixture_center(target, TRUE);
    LONG ready = flash ? flash_property(flash, L"ReadyState", FALSE, 0) : -1;
    printf("direct hwnd=%d ready=%ld visible center=0x%08lx background center=0x%08lx\n", !!target,
        ready, (unsigned long)visible, (unsigned long)background);
    after = after && ready == 4 && visible == RGB(255, 0, 0) && background == RGB(255, 0, 0);

    /* 再遇到已是 Direct 的对象，上一引用和当前对象保持同一身份。 */
    BOOL repeat = element && prepare_outer_flash_mode(element, TRUE);
    IHTMLElement *same = find_fixture(document);
    IUnknown *old_id = NULL, *new_id = NULL;
    if (element) IHTMLElement_QueryInterface(element, &IID_IUnknown, (void **)&old_id);
    if (same) IHTMLElement_QueryInterface(same, &IID_IUnknown, (void **)&new_id);
    repeat = repeat && old_id && old_id == new_id;
    if (new_id) IUnknown_Release(new_id);
    if (old_id) IUnknown_Release(old_id);
    printf("already-direct: %s\n", repeat ? "PASS" : "FAIL");
    if (same) IHTMLElement_Release(same);
    if (flash) IDispatch_Release(flash);

    /* 手动关闭 3D 时，从已经是 Direct 的对象也能切回 Window。 */
    BOOL restored = element && prepare_outer_flash_mode(element, FALSE);
    if (element) IHTMLElement_Release(element);
    pump_for(500);
    element = find_fixture(document);
    flash = fixture_flash(element);
    restored = check_text_property(flash, L"WMode", L"window") && restored;
    if (flash) IDispatch_Release(flash);
    if (element) IHTMLElement_Release(element);
    if (*movie) DeleteFileW(movie);
    IHTMLDocument2_Release(document);
    return before && rebuilt && after && repeat && restored;
}

int main(void)
{
    DWORD behavior = INTERNET_SUPPRESS_COOKIE_PERSIST;
    if (!InternetSetOptionW(NULL, INTERNET_OPTION_SUPPRESS_BEHAVIOR, &behavior, sizeof(behavior))) return 2;
    configure_dpi_awareness();
    if (FAILED(OleInitialize(NULL))) return 2;
    HMODULE atl = LoadLibraryW(L"atl.dll");
    atl_ax_win_init_t initialize = atl ? (atl_ax_win_init_t)GetProcAddress(atl, "AtlAxWinInit") : NULL;
    g_atl_ax_get_control = atl ? (atl_ax_get_control_t)GetProcAddress(atl, "AtlAxGetControl") : NULL;
    if (!initialize || !g_atl_ax_get_control || !initialize()) return 2;
    /* 独立且不激活的窗口，Flash 有绘制目标，现有游戏窗口不参与测试。 */
    g_host_window = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, L"STATIC", L"", WS_POPUP, 0, 0, 950, 600,
        NULL, NULL, GetModuleHandleW(NULL), NULL);
    if (!g_host_window) return 2;
    ShowWindow(g_host_window, SW_SHOWNOACTIVATE);
    wcscpy(g_page_url, L"about:blank");
    if (host_window_proc(g_host_window, WM_HOST_RELOAD, TRUE, 0) != 0) return 1;
    BOOL first = check_nested_fixture();
    BOOL reload = check_nested_fixture();
    destroy_browser();
    DestroyWindow(g_host_window);
    OleUninitialize();
    return first && reload ? 0 : 1;
}
