// Personal Mac builds only. Terminal starts this supervisor with a one-shot
// local socket address. Never put a profile, project or credential in shell input.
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
    fputs("AIUsageMonitor: CLI could not start. Please reopen it from the account card.\n", stderr);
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

static int set_home_path(const char *key, const char *home, const char *suffix) {
    char path[PATH_MAX];
    int n = snprintf(path, sizeof path, "%s/%s", home, suffix);
    return n < 0 || (size_t)n >= sizeof path || setenv(key, path, 1);
}

// Mirror CliProcess.Antigravity, including for shells with a shared Google login.
static int agy_environment(const char *home) {
    const char *drop[] = {"GEMINI_API_KEY", "GOOGLE_API_KEY", "GOOGLE_APPLICATION_CREDENTIALS",
        "AGY_ADC_AUTH", "GOOGLE_CLOUD_PROJECT", "GOOGLE_CLOUD_QUOTA_PROJECT", "CLOUDSDK_CONFIG",
        "CLOUDSDK_AUTH_ACCESS_TOKEN", "GOOGLE_OAUTH_ACCESS_TOKEN", "GEMINI_CLI_HOME",
        "AGY_HOME", "AGY_CLI_HOME", "CODEX_HOME", "CODEX_SQLITE_HOME", NULL};
    for (int i = 0; drop[i]; i++) if (unsetenv(drop[i])) return -1;
    return setenv("HOME", home, 1) || setenv("AGY_CLI_FORCE_FILE_TOKEN_STORAGE", "1", 1) ||
        setenv("AGY_CLI_DISABLE_AUTO_UPDATE", "true", 1) ||
        set_home_path("XDG_CONFIG_HOME", home, ".config") ||
        set_home_path("XDG_DATA_HOME", home, ".local/share") ||
        set_home_path("XDG_CACHE_HOME", home, ".cache") ||
        set_home_path("XDG_STATE_HOME", home, ".local/state");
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
    if (channel < 0 || read(channel,&tool,1) != 1 || (tool != 'C' && tool != 'A') ||
        read(channel, &count, 1) != 1 || count > MAX_EXTRA ||
        !read_path(channel, exe) || !read_path(channel, home) ||
        !read_path(channel, tmp) || !read_path(channel, project) || !read_path(channel, data)) return fail();

    for (int i = 0; i < count; i++) {
        struct stat st;
        if (!read_path(channel, extra[i]) || lstat(extra[i], &st) || !S_ISDIR(st.st_mode)) return fail();
    }

    int agy = tool == 'A';
    int lease = lock_profile(home, data, agy);
    if (lease < 0 || chdir(project)) return fail();
    if (unsetenv("OPENAI_API_KEY") || unsetenv("CODEX_API_KEY") || unsetenv("CODEX_ACCESS_TOKEN") ||
        unsetenv("CODEX_THREAD_ID") || unsetenv("CODEX_SHELL") ||
        (agy ? agy_environment(home) :
            (setenv("CODEX_HOME",home,1) || setenv("CODEX_SQLITE_HOME",home,1))) ||
        setenv("TMPDIR",tmp,1) || setenv("TEMP",tmp,1) || setenv("TMP",tmp,1)) return fail();

    // A late Terminal opening cannot run a cancelled/expired request.
    char go;
    if (write(channel, "R", 1)!=1 || read(channel,&go,1)!=1 || go!='G') return fail();
    signal(SIGINT,wait_for_child);
    signal(SIGQUIT,wait_for_child);
    signal(SIGHUP,wait_for_child);
    signal(SIGTERM,wait_for_child);
    char *args[5 + 2 * MAX_EXTRA] = {exe};
    int n = 1;
    if (agy) args[n++] = "--no-server"; // never attach to another account's server
    else {
        args[n++] = "--no-daemon";
        args[n++] = "-c";
        args[n++] = "cli_auth_credentials_store=file";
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
    close(lease);
    int result = WIFEXITED(status) ? WEXITSTATUS(status) : 128+WTERMSIG(status);
    // An interrupt or window close is an intentional end to the session.
    int cancelled = result == 128+SIGINT || result == 128+SIGHUP || result == 128+SIGTERM;
    (void)write(channel,result==0 || cancelled ? "0" : "1",1);
    return result;
}
