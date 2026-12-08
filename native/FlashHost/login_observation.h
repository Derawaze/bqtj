/* 每个宿主进程独立维护登录观察；提交锁不等于认证结果，输出只含固定状态和数值。 */
enum login_evidence {
    LOGIN_PAGE = 1, LOGIN_FRAME_CREATED = 2, LOGIN_FRAME_LOADED = 4,
    LOGIN_FIELDS = 8, LOGIN_CAPTCHA = 16, LOGIN_SUBMITTED = 32, LOGIN_AUTHENTICATED = 64
};
static unsigned int g_login_generation;
static unsigned int g_login_evidence;
static BOOL g_login_observation_finished;
static long g_login_document_mode; /* 当前登录文档的兼容模式，变化时才报告。 */
static const char *g_login_last_state;
static void (*g_login_observer)(unsigned int generation, const char *state,
    const char *role, unsigned int evidence, long code);

static void login_report(const char *state, const char *role, long code)
{
    if (g_login_observation_finished) return;
    /* 轮询只报告状态变化；导航失败保留每次错误码，不记录网页地址或正文。 */
    if (!code && g_login_last_state && !strcmp(g_login_last_state, state)) return;
    g_login_last_state = state;
    if (g_login_observer) g_login_observer(g_login_generation, state, role, g_login_evidence, code);
}

static void login_observation_reset(void)
{
    ++g_login_generation;
    g_login_evidence = 0;
    g_login_last_state = NULL;
    g_login_document_mode = 0;
    g_login_observation_finished = FALSE;
    login_report("observing", "game", 0);
}

static void login_observation_timeout(void)
{
    login_report("timeout", "other", 0);
    g_login_observation_finished = TRUE;
}
