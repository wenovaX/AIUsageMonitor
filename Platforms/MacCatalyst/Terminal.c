// Personal Mac builds only. Terminal starts this supervisor with a one-shot
// local socket address. Never put a profile, project or credential in shell input.
#include <CommonCrypto/CommonDigest.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <unistd.h>

extern char **environ;
enum { MAX_EXTRA = 7 }; // TerminalProjects.MaxFolders - 1

static int fail(void) {
    fputs("AI Deck: CLI could not start. Please reopen it from the account card.\n", stderr);
    return 1;
}

static int handshake(const char *address) {
    struct sockaddr_un addr = { .sun_family = AF_UNIX };
    if (*address != '/' || strlcpy(addr.sun_path, address, sizeof addr.sun_path) >= sizeof addr.sun_path) return -1;
    int fd = socket(AF_UNIX, SOCK_STREAM, 0);
    if (fd < 0 || connect(fd, (struct sockaddr *)&addr, sizeof addr) ||
        fcntl(fd, F_SETFD, FD_CLOEXEC) < 0) return -1;
    uid_t user;
    gid_t group;
    if (getpeereid(fd, &user, &group) || user != getuid()) return -1;
    int one = 1;
    struct timeval timeout = { .tv_sec = 45 };
    if (setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, sizeof one) ||
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &timeout, sizeof timeout)) return -1;
    return fd;
}

static int read_path(int fd, char *s) {
    for (size_t i=0; i<PATH_MAX; i++) {
        if (read(fd, &s[i], 1) != 1) return 0;
        if (!s[i]) return s[0]=='/';
    }
    return 0;
}

static int lock_profile(const char *home, const char *data, int agy) {
    // Keep both locks in the supervisor AND the child across exec. On app quit,
    // the child's terminal is still live. Closing the last descriptor releases it.
    int tree = open(data, O_RDONLY|O_DIRECTORY|O_NOFOLLOW);
    if (tree < 0 || flock(tree, LOCK_SH|LOCK_NB)) return -1;
    int base = open(home, O_RDONLY|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
    struct stat auth, st;
    int dir = base;
    if (agy) {
        int gemini = openat(base, ".gemini", O_RDONLY|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
        if (gemini < 0) return -1;
        dir = openat(gemini, "antigravity-cli", O_RDONLY|O_DIRECTORY|O_NOFOLLOW|O_CLOEXEC);
        close(gemini);
    }
    const char *login = agy ? "antigravity-oauth-token-unified" : "auth.json";
    if (dir < 0 || fstatat(dir, login, &auth, AT_SYMLINK_NOFOLLOW) ||
        !S_ISREG(auth.st_mode) || auth.st_uid != getuid() || auth.st_nlink != 1 || !auth.st_size) return -1;
    if (agy) close(dir);
    int fd = openat(base, ".aiusage-terminal", O_RDWR|O_CREAT|O_NOFOLLOW|O_NONBLOCK, 0600);
    close(base);
    if (fd < 0 || fstat(fd,&st) || !S_ISREG(st.st_mode) || st.st_uid != getuid() ||
        st.st_nlink != 1 || flock(fd, LOCK_EX|LOCK_NB)) return -1;
    return fd;
}

// External sessions do not use a managed profile or its credential store. The
// supervisor and CLI share an advisory lease under AI Deck's own data directory.
static int external_tree = -1, external_lease = -1;
static char external_name[sizeof ".aideck-resume-" + CC_SHA256_DIGEST_LENGTH * 2];

static void release_external(void) {
    struct stat locked, current;
    if (external_lease >= 0 && !fstat(external_lease, &locked) &&
        !fstatat(external_tree, external_name, &current, AT_SYMLINK_NOFOLLOW) &&
        current.st_dev == locked.st_dev && current.st_ino == locked.st_ino)
        unlinkat(external_tree, external_name, 0);
}

static int read_conversation(int channel, char id[37]) {
    int nonzero = 0;
    for (int i = 0; i < 36; i++) {
        if (read(channel, &id[i], 1) != 1) return 0;
        if (i == 8 || i == 13 || i == 18 || i == 23) {
            if (id[i] != '-') return 0;
        } else {
            if (!((id[i] >= '0' && id[i] <= '9') || (id[i] >= 'a' && id[i] <= 'f'))) return 0;
            if (id[i] != '0') nonzero = 1;
        }
    }
    return nonzero && read(channel, &id[36], 1) == 1 && !id[36];
}

static int lock_external(const char *data, const char *id) {
    unsigned char digest[CC_SHA256_DIGEST_LENGTH];
    if (!CC_SHA256(id, 36, digest)) return -1;
    size_t offset = strlcpy(external_name, ".aideck-resume-", sizeof external_name);
    for (size_t i = 0; i < sizeof digest; i++)
        snprintf(external_name + offset + 2*i, 3, "%02X", digest[i]);
    external_tree = open(data, O_RDONLY|O_DIRECTORY|O_NOFOLLOW);
    if (external_tree < 0 || flock(external_tree, LOCK_SH|LOCK_NB)) return -1;
    int fd = openat(external_tree, external_name, O_RDWR|O_CREAT|O_NOFOLLOW|O_NONBLOCK, 0600);
    struct stat st;
    if (fd < 0 || flock(fd, LOCK_EX|LOCK_NB) || fstat(fd, &st) ||
        !S_ISREG(st.st_mode) || st.st_uid != getuid() || st.st_nlink != 1 || st.st_size ||
        atexit(release_external)) return -1;
    external_lease = fd;
    return fd;
}

static int set_home_path(const char *key, const char *home, const char *suffix) {
    char path[PATH_MAX];
    int n = snprintf(path, sizeof path, "%s/%s", home, suffix);
    return n < 0 || (size_t)n >= sizeof path || setenv(key, path, 1);
}

static int clear_provider_environment(void) {
    const char *drop[] = {"GEMINI_API_KEY", "GOOGLE_API_KEY", "GOOGLE_APPLICATION_CREDENTIALS",
        "AGY_ADC_AUTH", "GOOGLE_CLOUD_PROJECT", "GOOGLE_CLOUD_QUOTA_PROJECT", "CLOUDSDK_CONFIG",
        "CLOUDSDK_AUTH_ACCESS_TOKEN", "GOOGLE_OAUTH_ACCESS_TOKEN", "GEMINI_CLI_HOME",
        "AGY_HOME", "AGY_CLI_HOME", "CODEX_HOME", "CODEX_SQLITE_HOME", NULL};
    for (int i = 0; drop[i]; i++) if (unsetenv(drop[i])) return -1;
    return 0;
}

// Mirror CliProcess.Antigravity, including for shells with a shared Google login.
static int agy_environment(const char *home) {
    if (clear_provider_environment()) return -1;
    return setenv("HOME", home, 1) || setenv("AGY_CLI_FORCE_FILE_TOKEN_STORAGE", "1", 1) ||
        setenv("AGY_CLI_DISABLE_AUTO_UPDATE", "true", 1) ||
        set_home_path("XDG_CONFIG_HOME", home, ".config") ||
        set_home_path("XDG_DATA_HOME", home, ".local/share") ||
        set_home_path("XDG_CACHE_HOME", home, ".cache") ||
        set_home_path("XDG_STATE_HOME", home, ".local/state");
}

// A resumed thread must not inherit a remote server, provider override or
// preloaded module from the Terminal shell, regardless of who owns the home.
static int clear_resume_environment(void) {
    const char *drop[] = {"AGY_CLI_FORCE_FILE_TOKEN_STORAGE", "GOOGLE_GEMINI_BASE_URL",
        "AIDECK_OPENAI_API_KEY", "OPENAI_BASE_URL", "OPENAI_API_BASE", "CODEX_AUTH_TOKEN",
        "CODEX_INTERNAL_ORIGINATOR_OVERRIDE", "CODEX_REMOTE", "CODEX_REMOTE_TOKEN", "NODE_OPTIONS", NULL};
    if (clear_provider_environment()) return -1;
    for (int i = 0; drop[i]; i++) if (unsetenv(drop[i])) return -1;
    return 0;
}

static int external_environment(int agy, const char *home, const char *database) {
    if (!agy) return setenv("CODEX_HOME", home, 1) || setenv("CODEX_SQLITE_HOME", database, 1);
    char expected[PATH_MAX];
    int n = snprintf(expected, sizeof expected, "%s/.gemini/antigravity-cli", home);
    if (n < 0 || (size_t)n >= sizeof expected || strcmp(expected, database)) return -1;
    return setenv("HOME", home, 1) || setenv("AGY_CLI_DISABLE_AUTO_UPDATE", "true", 1);
}

// The verifier may have taken time to check a live index. A replacement at the
// same path must not receive the conversation that was approved for its predecessor.
static int same_target(const char *path, const struct stat *expected) {
    struct stat current;
    return !stat(path, &current) && expected->st_dev == current.st_dev && expected->st_ino == current.st_ino;
}

// A caught signal returns to its default disposition on exec. The TTY delivers
// interrupt/close signals to the foreground group; the supervisor waits for the CLI.
static void wait_for_child(int sig) { (void)sig; }

int main(int argc, char **argv) {
    if (argc != 2 || !isatty(0) || !isatty(1) || !isatty(2)) return fail();
    umask(077);
    int channel = handshake(argv[1]);
    char exe[PATH_MAX], home[PATH_MAX], tmp[PATH_MAX], project[PATH_MAX], data[PATH_MAX];
    char tool, extra[MAX_EXTRA][PATH_MAX];
    unsigned char count;
    if (channel < 0 || read(channel,&tool,1) != 1 ||
        (tool != 'C' && tool != 'A' && tool != 'c' && tool != 'a' && tool != 'R') ||
        read(channel, &count, 1) != 1 || count > MAX_EXTRA ||
        !read_path(channel, exe) || !read_path(channel, home) ||
        !read_path(channel, tmp) || !read_path(channel, project) || !read_path(channel, data)) return fail();

    int external = tool == 'a' || tool == 'c';
    // R uses the managed Codex lease and temp directory, never an external DB.
    int resume = external || tool == 'R';
    char conversation[37];
    struct stat image, profile, third_path;
    if (resume && (count || !read_conversation(channel, conversation) ||
        stat(exe, &image) || !S_ISREG(image.st_mode) ||
        lstat(home, &profile) || !S_ISDIR(profile.st_mode) ||
        lstat(tmp, &third_path) || !S_ISDIR(third_path.st_mode))) return fail();
    if (tool == 'R') {
        char expected[PATH_MAX];
        int n = snprintf(expected, sizeof expected, "%s/tmp", home);
        if (n < 0 || (size_t)n >= sizeof expected || strcmp(tmp, expected)) return fail();
    }
    for (int i = 0; i < count; i++) {
        struct stat st;
        if (!read_path(channel, extra[i]) || lstat(extra[i], &st) || !S_ISDIR(st.st_mode)) return fail();
    }

    int agy = tool == 'A' || tool == 'a';
    int lease = external ? lock_external(data, conversation) : lock_profile(home, data, agy);
    if (lease < 0 || chdir(project)) return fail();
    if (unsetenv("OPENAI_API_KEY") || unsetenv("CODEX_API_KEY") || unsetenv("CODEX_ACCESS_TOKEN") ||
        unsetenv("CODEX_THREAD_ID") || unsetenv("CODEX_SHELL")) return fail();
    if (resume && clear_resume_environment()) return fail();
    if (external) {
        // The third path is the original SQLite directory, never a temp override.
        if (external_environment(agy, home, tmp)) return fail();
    } else if ((agy ? agy_environment(home) :
            (setenv("CODEX_HOME",home,1) || setenv("CODEX_SQLITE_HOME",home,1))) ||
        setenv("TMPDIR",tmp,1) || setenv("TEMP",tmp,1) || setenv("TMP",tmp,1)) return fail();

    // A late Terminal opening cannot run a cancelled/expired request.
    char go;
    if (write(channel, "R", 1)!=1 || read(channel,&go,1)!=1 || go!='G') return fail();
    signal(SIGINT,wait_for_child);
    signal(SIGQUIT,wait_for_child);
    signal(SIGHUP,wait_for_child);
    signal(SIGTERM,wait_for_child);
    char *args[7 + 2 * MAX_EXTRA] = {exe};
    int n = 1;
    args[n++] = agy ? "--no-server" : "--no-daemon";
    if (!agy) {
        // Both Codex paths verify the login in the selected home's auth.json.
        args[n++] = "-c";
        args[n++] = "cli_auth_credentials_store=file";
    }
    if (resume) {
        struct stat cwd, current;
        if (!same_target(exe, &image) || !same_target(home, &profile) || !same_target(tmp, &third_path) ||
            stat(".", &cwd) || lstat(project, &current) ||
            current.st_dev != cwd.st_dev || current.st_ino != cwd.st_ino) return fail();
        args[n++] = agy ? "--conversation" : "resume";
        args[n++] = conversation;
    }
    for (int i = 0; i < count; i++) {
        args[n++] = "--add-dir";
        args[n++] = extra[i];
    }
    args[n] = NULL;
    pid_t child;
    if (posix_spawn(&child,exe,NULL,NULL,args,environ)) return fail();
    (void)write(channel,"S",1);
    int status;
    while (waitpid(child,&status,0)<0) if (errno!=EINTR) return fail();
    if (!external) close(lease); // external lease stays locked through release_external
    int result = WIFEXITED(status) ? WEXITSTATUS(status) : 128+WTERMSIG(status);
    // An interrupt or window close is an intentional end to the session.
    int cancelled = result == 128+SIGINT || result == 128+SIGHUP || result == 128+SIGTERM;
    (void)write(channel,result==0 || cancelled ? "0" : "1",1);
    return result;
}
