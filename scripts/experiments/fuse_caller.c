/* Kickoff 5 correction, item 3: which caller id does FUSE report, and when?
 * A one-file read-only passthrough ("/f" -> argv[2]) that logs, for open, read, flush and
 * release, the id in fuse_context.pid beside the daemon's own process id, and whether that id
 * is one of the daemon's threads (/proc/self/task/<id>). Commands on stdin make the daemon
 * itself act as "the server": "server" reads /f from two new threads; "ffmpeg <bin>" runs
 * ffmpeg on /f as a child; "inherit" opens /f, forks a child that closes its copy of the fd
 * (flush from the child), then closes its own. Build: gcc -O1 -o fc fuse_caller.c $(pkg-config --cflags --libs fuse3)
 */
#define FUSE_USE_VERSION 312
#include <fuse.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <errno.h>
#include <fcntl.h>
#include <unistd.h>
#include <pthread.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <sys/syscall.h>

static const char *backing;
static char mnt[4096];
static char label[64] = "-";

static void note(const char *op, int fhflags) {
    struct fuse_context *c = fuse_get_context();
    char task[64];
    snprintf(task, sizeof task, "/proc/self/task/%d", c->pid);
    struct stat st;
    int own = c->pid > 0 && stat(task, &st) == 0;
    char comm[64] = "?";
    if (c->pid > 0) {
        char p[64]; snprintf(p, sizeof p, "/proc/%d/comm", c->pid);
        FILE *f = fopen(p, "r");
        if (f) { if (fgets(comm, sizeof comm, f)) comm[strcspn(comm, "\n")] = 0; fclose(f); }
    }
    fprintf(stderr, "case=%-10s op=%-7s ctx.pid=%-7d daemon.pid=%-7d daemon.thread=%-3s comm=%s flags=0x%x\n",
            label, op, c->pid, getpid(), own ? "yes" : "no", comm, fhflags);
}

static int fc_getattr(const char *path, struct stat *st, struct fuse_file_info *fi) {
    (void)fi;
    if (strcmp(path, "/") == 0) { memset(st, 0, sizeof *st); st->st_mode = S_IFDIR | 0555; st->st_nlink = 2; return 0; }
    if (strcmp(path, "/f") == 0) { if (stat(backing, st) != 0) return -errno; st->st_mode = S_IFREG | 0444; return 0; }
    return -ENOENT;
}
static int fc_readdir(const char *path, void *buf, fuse_fill_dir_t fill, off_t off, struct fuse_file_info *fi, enum fuse_readdir_flags fl) {
    (void)path; (void)off; (void)fi; (void)fl;
    fill(buf, ".", NULL, 0, 0); fill(buf, "..", NULL, 0, 0); fill(buf, "f", NULL, 0, 0); return 0;
}
static int fc_open(const char *path, struct fuse_file_info *fi) {
    note("open", fi->flags);
    if (strcmp(path, "/f") != 0) return -ENOENT;
    int fd = open(backing, O_RDONLY); if (fd < 0) return -errno; fi->fh = fd; return 0;
}
static int seen_read;
static int fc_read(const char *path, char *buf, size_t size, off_t off, struct fuse_file_info *fi) {
    (void)path;
    if (__sync_fetch_and_add(&seen_read, 1) < 400) note("read", fi->flags);
    ssize_t n = pread(fi->fh, buf, size, off); return n < 0 ? -errno : (int)n;
}
static int fc_flush(const char *path, struct fuse_file_info *fi) { (void)path; note("flush", fi->flags); return 0; }
static int fc_release(const char *path, struct fuse_file_info *fi) { (void)path; note("release", fi->flags); close(fi->fh); return 0; }

static struct fuse *fuse;
static void *loop(void *a) { (void)a; struct fuse_loop_config *cfg = fuse_loop_cfg_create(); fuse_loop_cfg_set_max_threads(cfg, 4); fuse_loop_mt(fuse, cfg); return NULL; }
static void *reader(void *a) {
    (void)a; char p[4200], b[65536]; snprintf(p, sizeof p, "%s/f", mnt);
    fprintf(stderr, "  [server reader thread tid=%ld]\n", (long)syscall(SYS_gettid));
    int fd = open(p, O_RDONLY); if (fd < 0) { perror("open"); return NULL; }
    for (int i = 0; i < 4 && read(fd, b, sizeof b) > 0; i++) { }
    close(fd); return NULL;
}

int main(int argc, char **argv) {
    if (argc < 3) { fprintf(stderr, "usage: fc <mountpoint> <backing file>\n"); return 2; }
    realpath(argv[1], mnt); backing = argv[2];
    static const struct fuse_operations ops = { .getattr = fc_getattr, .readdir = fc_readdir, .open = fc_open,
        .read = fc_read, .flush = fc_flush, .release = fc_release };
    char *fargv[] = { "fc", "-o", "fsname=fc", NULL };
    struct fuse_args args = FUSE_ARGS_INIT(3, fargv);
    fuse = fuse_new(&args, &ops, sizeof ops, NULL);
    if (!fuse || fuse_mount(fuse, mnt) != 0) { fprintf(stderr, "mount failed\n"); return 1; }
    pthread_t lt; pthread_create(&lt, NULL, loop, NULL);
    fprintf(stderr, "daemon pid=%d main tid=%ld\n", getpid(), (long)syscall(SYS_gettid));
    char line[4400];
    while (fgets(line, sizeof line, stdin)) {
        line[strcspn(line, "\n")] = 0;
        seen_read = 0;
        if (strncmp(line, "label ", 6) == 0) { snprintf(label, sizeof label, "%s", line + 6); continue; }
        if (strcmp(line, "server") == 0) {
            snprintf(label, sizeof label, "server");
            pthread_t t1, t2; pthread_create(&t1, NULL, reader, NULL); pthread_create(&t2, NULL, reader, NULL);
            pthread_join(t1, NULL); pthread_join(t2, NULL);
        } else if (strncmp(line, "ffmpeg ", 7) == 0) {
            snprintf(label, sizeof label, "ffmpeg");
            char p[4200]; snprintf(p, sizeof p, "%s/f", mnt);
            pid_t c = fork();
            if (c == 0) { int dn = open("/dev/null", O_WRONLY); dup2(dn, 1); dup2(dn, 2);
                execl(line + 7, "ffmpeg", "-v", "error", "-i", p, "-t", "2", "-f", "null", "-", (char *)NULL); _exit(127); }
            fprintf(stderr, "  [ffmpeg child pid=%d]\n", c);
            int s; waitpid(c, &s, 0);
        } else if (strcmp(line, "inherit") == 0) {
            snprintf(label, sizeof label, "inherit");
            char p[4200]; snprintf(p, sizeof p, "%s/f", mnt);
            int fd = open(p, O_RDONLY);
            pid_t c = fork();
            if (c == 0) { close(fd); _exit(0); }
            fprintf(stderr, "  [child pid=%d closes its copy first]\n", c);
            int s; waitpid(c, &s, 0); close(fd);
        } else if (strcmp(line, "quit") == 0) break;
        usleep(300000);
        fprintf(stderr, "--- end %s\n", label);
    }
    fuse_exit(fuse); fuse_unmount(fuse); return 0;
}
