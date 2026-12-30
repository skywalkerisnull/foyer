/* The clock for the screenshots: loaded before everything else (LD_PRELOAD), it moves what time it is and nothing else, so what's timed still takes as long as it does.
   PICTURES_NOW is the moment the program starts at, in seconds since 1970; set_now moves it again. */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <stdlib.h>
#include <sys/time.h>
#include <time.h>

static long long ahead;

static int real(clockid_t id, struct timespec *at) {
    static int (*next)(clockid_t, struct timespec *);
    if (!next) next = (int (*)(clockid_t, struct timespec *))dlsym(RTLD_NEXT, "clock_gettime");
    return next(id, at);
}

void set_now(long long seconds) {
    struct timespec at;
    real(CLOCK_REALTIME, &at);
    ahead = seconds - at.tv_sec;
}

__attribute__((constructor)) static void begin(void) {
    const char *now = getenv("PICTURES_NOW");
    if (now) set_now(atoll(now));
}

int clock_gettime(clockid_t id, struct timespec *at) {
    int answer = real(id, at);
    if (id == CLOCK_REALTIME || id == CLOCK_REALTIME_COARSE) at->tv_sec += ahead;
    return answer;
}

int gettimeofday(struct timeval *restrict at, void *restrict zone) {
    (void)zone;
    struct timespec now;
    clock_gettime(CLOCK_REALTIME, &now);
    at->tv_sec = now.tv_sec;
    at->tv_usec = now.tv_nsec / 1000;
    return 0;
}

time_t time(time_t *at) {
    struct timespec now;
    clock_gettime(CLOCK_REALTIME, &now);
    if (at) *at = now.tv_sec;
    return now.tv_sec;
}
