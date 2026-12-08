#ifndef OEC_WAKEUP_H
#define OEC_WAKEUP_H
#include "oeconnect/types.h"
#ifdef __cplusplus
extern "C" {
#endif
/* Advisory SPSC notification: always recheck rings after waking. Persistent
 * notification closes the empty-check/wait race. Spurious/stale wakes allowed.
 * Names are centrally hashed, short enough for macOS's 31-character limit.
 * Windows uses an auto-reset named event; POSIX uses a named FIFO + poll (Darwin
 * lacks sem_timedwait). Each participant may create, allowing legacy producers. */
typedef struct oec_wakeup oec_wakeup_t;
OEC_API oec_status_t oec_wakeup_name(const char *region, char *out, size_t capacity);
OEC_API oec_status_t oec_wakeup_open(const char *region, int create, oec_wakeup_t **out);
OEC_API oec_status_t oec_wakeup_signal(oec_wakeup_t *wakeup);
/* timeout_ms >= 0. Returns 1 notification, 0 timeout/cancel, -1 error. */
OEC_API int oec_wakeup_wait(oec_wakeup_t *wakeup, int timeout_ms);
/* Cancel before joining a waiter. Close only after all handle users return. */
OEC_API void oec_wakeup_cancel(oec_wakeup_t *wakeup);
OEC_API void oec_wakeup_close(oec_wakeup_t *wakeup);
/* Only region owner unlinks after stopping publishers. Open handles live on. */
OEC_API oec_status_t oec_wakeup_unlink(const char *region);
#ifdef __cplusplus
}
#endif
#endif
