#define OEC_BUILDING_LIB
#include "oeconnect/wakeup.h"
#include <stdlib.h>
#include <stdio.h>
#include <stdatomic.h>
#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#else
#include <errno.h>
#include <fcntl.h>
#include <poll.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>
#endif
struct oec_wakeup {
    atomic_int cancelled;
#if defined(_WIN32)
    HANDLE event;
#else
    int fd;
#endif
};
oec_status_t oec_wakeup_name(const char *region, char *out, size_t capacity)
{
    if (!region || !*region || !out) return OEC_E_INVALID_ARG;
    uint64_t hash = UINT64_C(14695981039346656037);
    for (const unsigned char *p = (const unsigned char *)region; *p; ++p) {
        hash ^= *p;
        hash *= UINT64_C(1099511628211);
    }
#if defined(_WIN32)
    const char *prefix = "Local\\oec.w.";
#else
    const char *prefix = "/oec.w.";
#endif
    int n = snprintf(out, capacity, "%s%016llx", prefix, (unsigned long long)hash);
    return n >= 0 && (size_t)n < capacity ? OEC_OK : OEC_E_INVALID_ARG;
}
#if !defined(_WIN32)
static oec_status_t fifo_path(const char *region, char *path, size_t cap)
{
    char name[32];
    oec_status_t rc = oec_wakeup_name(region, name, sizeof(name));
    if (rc != OEC_OK) return rc;
    int n = snprintf(path, cap, "/tmp%s", name);
    return n >= 0 && (size_t)n < cap ? OEC_OK : OEC_E_INVALID_ARG;
}
#endif
oec_status_t oec_wakeup_open(const char *region, int create, oec_wakeup_t **out)
{
    char name[32];
    if (!out) return OEC_E_INVALID_ARG;
    *out = NULL;
    oec_status_t rc = oec_wakeup_name(region, name, sizeof(name));
    if (rc != OEC_OK) return rc;
    oec_wakeup_t *w = (oec_wakeup_t *)calloc(1, sizeof(*w));
    if (!w) return OEC_E_SYSCALL;
    atomic_init(&w->cancelled, 0);
#if defined(_WIN32)
    w->event = create ? CreateEventA(NULL, FALSE, FALSE, name)
                      : OpenEventA(EVENT_MODIFY_STATE | SYNCHRONIZE, FALSE, name);
    if (!w->event) { free(w); return OEC_E_SYSCALL; }
#else
    char path[64];
    if (fifo_path(region, path, sizeof(path)) != OEC_OK) { free(w); return OEC_E_INVALID_ARG; }
    if (create && mkfifo(path, 0600) != 0 && errno != EEXIST) { free(w); return OEC_E_SYSCALL; }
    w->fd = open(path, O_RDWR | O_NONBLOCK | O_CLOEXEC | O_NOFOLLOW);
    if (w->fd < 0) { free(w); return OEC_E_SYSCALL; }
    struct stat st;
    if (fstat(w->fd, &st) != 0 || !S_ISFIFO(st.st_mode) || st.st_uid != geteuid() || (st.st_mode & 0077)) {
        close(w->fd); free(w); return OEC_E_SYSCALL;
    }
#endif
    *out = w;
    return OEC_OK;
}
oec_status_t oec_wakeup_signal(oec_wakeup_t *w)
{
    if (!w) return OEC_E_INVALID_ARG;
#if defined(_WIN32)
    return SetEvent(w->event) ? OEC_OK : OEC_E_SYSCALL;
#else
    /* Never reset notification on the producer: a concurrent consumer may have
     * already checked the ring. Coalesce while the FIFO is readable/full. */
    struct pollfd fd = {w->fd, POLLIN, 0};
    if (poll(&fd, 1, 0) > 0 && (fd.revents & POLLIN)) return OEC_OK;
    const unsigned char token = 1;
    ssize_t result;
    do { result = write(w->fd, &token, 1); } while (result < 0 && errno == EINTR);
    return result == 1 || (result < 0 && errno == EAGAIN) ? OEC_OK : OEC_E_SYSCALL;
#endif
}
int oec_wakeup_wait(oec_wakeup_t *w, int timeout_ms)
{
    if (!w || timeout_ms < 0) return -1;
    if (atomic_load_explicit(&w->cancelled, memory_order_acquire)) return 0;
#if defined(_WIN32)
    DWORD result = WaitForSingleObject(w->event, (DWORD)timeout_ms);
    if (atomic_load_explicit(&w->cancelled, memory_order_acquire)) return 0;
    return result == WAIT_OBJECT_0 ? 1 : result == WAIT_TIMEOUT ? 0 : -1;
#else
    struct timespec start, now;
    if (clock_gettime(CLOCK_MONOTONIC, &start) != 0) return -1;
    int remaining = timeout_ms;
    for (;;) {
        struct pollfd fd = {w->fd, POLLIN, 0};
        int result = poll(&fd, 1, remaining);
        if (atomic_load_explicit(&w->cancelled, memory_order_acquire)) return 0;
        if (result == 0) return 0;
        if (result > 0) {
            if (!(fd.revents & POLLIN)) return -1;
            unsigned char token;
            if (read(w->fd, &token, 1) == 1) return 1;
            if (errno != EAGAIN && errno != EINTR) return -1;
        } else if (errno != EINTR) return -1;
        if (clock_gettime(CLOCK_MONOTONIC, &now) != 0) return -1;
        int64_t elapsed = (int64_t)(now.tv_sec - start.tv_sec) * 1000 + (now.tv_nsec - start.tv_nsec) / 1000000;
        if (elapsed >= timeout_ms) return 0;
        remaining = timeout_ms - (int)elapsed;
    }
#endif
}
void oec_wakeup_cancel(oec_wakeup_t *w)
{
    if (w) { atomic_store_explicit(&w->cancelled, 1, memory_order_release); (void)oec_wakeup_signal(w); }
}
void oec_wakeup_close(oec_wakeup_t *w)
{
    if (!w) return;
#if defined(_WIN32)
    CloseHandle(w->event);
#else
    close(w->fd);
#endif
    free(w);
}
oec_status_t oec_wakeup_unlink(const char *region)
{
    char name[32];
    oec_status_t rc = oec_wakeup_name(region, name, sizeof(name));
    if (rc != OEC_OK) return rc;
#if defined(_WIN32)
    return OEC_OK;
#else
    char path[64];
    if (fifo_path(region, path, sizeof(path)) != OEC_OK) return OEC_E_INVALID_ARG;
    return unlink(path) == 0 || errno == ENOENT ? OEC_OK : OEC_E_SYSCALL;
#endif
}
