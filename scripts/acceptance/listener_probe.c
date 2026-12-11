/*
 * Stand-in for ffprobe, used by the acceptance suite's listener test (kickoff 5 finding 4: no test
 * hook in shipped code). The suite starts a test server whose ffmpeg folder holds the real ffmpeg
 * (a link) and this program as "ffprobe". When the server probes an archive item, it runs this
 * program with the item's loopback URL: the server's own child, with the configured probe path as
 * its executable, which is exactly the kind of peer the listener allows (R5.7). The program asks
 * the listener the questions the suite cannot ask from outside, writes the answers to a file, and
 * then runs the real ffprobe on the same film's plain copy, so the probe still succeeds.
 *
 * Configuration: a file "listener-probe.conf" next to this program, lines "key=value":
 *   real=<real ffprobe>  local=<plain copy of the film>  outside=<URL path of an archive outside
 *   the library folders, with the right token>  result=<file to write>
 * Without a loopback URL among the arguments it only runs the real ffprobe.
 */
#include <ctype.h>
#include <arpa/inet.h>
#include <libgen.h>
#include <netinet/in.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <unistd.h>

static char real[4096], local[4096], outside[8192], result[4096];

static void conf(const char *self) {
    char path[4096], dir[4096], line[8192];
    snprintf(dir, sizeof dir, "%s", self);
    snprintf(path, sizeof path, "%s/listener-probe.conf", dirname(dir));
    FILE *f = fopen(path, "r");
    if (!f) return;
    while (fgets(line, sizeof line, f)) {
        line[strcspn(line, "\n")] = 0;
        char *eq = strchr(line, '=');
        if (!eq) continue;
        *eq = 0;
        char *target = !strcmp(line, "real") ? real : !strcmp(line, "local") ? local
                     : !strcmp(line, "outside") ? outside : !strcmp(line, "result") ? result : NULL;
        size_t size = target == outside ? sizeof outside : sizeof real;
        if (target) snprintf(target, size, "%s", eq + 1);
    }
    fclose(f);
}

/* One HTTP/1.1 request to 127.0.0.1:port; returns the status code, or -1. */
static int ask(int port, const char *method, const char *path, const char *range) {
    int s = socket(AF_INET, SOCK_STREAM, 0);
    if (s < 0) return -1;
    struct sockaddr_in a = {0};
    a.sin_family = AF_INET;
    a.sin_port = htons(port);
    a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    if (connect(s, (struct sockaddr *)&a, sizeof a) != 0) { close(s); return -1; }
    /* Percent-encode what may not appear raw in a request line (spaces, brackets...), as ffmpeg
       does with the paths Jellyfin gives it. */
    char enc[12288];
    size_t e = 0;
    for (const unsigned char *c = (const unsigned char *)path; *c && e + 4 < sizeof enc; c++) {
        if (isalnum(*c) || strchr("/-._~%!$&'()*+,;=:@", *c)) enc[e++] = (char)*c;
        else e += (size_t)snprintf(enc + e, sizeof enc - e, "%%%02X", *c);
    }
    enc[e] = 0;
    char req[16384];
    int n = snprintf(req, sizeof req, "%s %s HTTP/1.1\r\nHost: 127.0.0.1\r\n%s%s%sConnection: close\r\n\r\n",
                     method, enc, range ? "Range: " : "", range ? range : "", range ? "\r\n" : "");
    if (write(s, req, n) != n) { close(s); return -1; }
    char buf[64] = {0};
    ssize_t got = read(s, buf, sizeof buf - 1);
    close(s);
    int code = -1;
    if (got > 12) sscanf(buf, "HTTP/1.%*d %d", &code);
    return code;
}

int main(int argc, char **argv) {
    conf(argv[0]);
    if (!real[0]) { fprintf(stderr, "listener-probe: no real ffprobe configured\n"); return 1; }
    const char *prefix = "http://127.0.0.1:";
    for (int i = 1; i < argc; i++) {
        if (strncmp(argv[i], prefix, strlen(prefix)) != 0) continue;
        int port = atoi(argv[i] + strlen(prefix));
        const char *path = strchr(argv[i] + strlen(prefix), '/');
        if (!path || !result[0]) break;
        FILE *out = fopen(result, "w");
        if (out) {
            fprintf(out, "pid=%d\n", (int)getpid());
            fprintf(out, "range=%d\n", ask(port, "GET", path, "bytes=0-15"));
            fprintf(out, "head=%d\n", ask(port, "HEAD", path, NULL));
            fprintf(out, "post=%d\n", ask(port, "POST", path, NULL));
            /* The token is the first path segment: the same request with it changed. */
            char wrong[16384];
            snprintf(wrong, sizeof wrong, "%s", path);
            if (strlen(wrong) > 2) wrong[1] = wrong[1] == '0' ? '1' : '0';
            fprintf(out, "wrong-token=%d\n", ask(port, "GET", wrong, "bytes=0-15"));
            if (outside[0]) fprintf(out, "outside=%d\n", ask(port, "GET", outside, "bytes=0-15"));
            fprintf(out, "done=1\n");
            fclose(out);
        }
        if (local[0]) argv[i] = local;
        break;
    }
    argv[0] = real;
    execv(real, argv);
    perror("listener-probe: execv");
    return 1;
}
