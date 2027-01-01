// Stands in for Solace's library in the tests: the same functions, and messages from a file instead of a broker.
// It writes down what it is asked for, and loses the first connection after a while.
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

typedef struct { void *function; void *user; } callback_t;
typedef struct { callback_t old, events, messages; } callbacks_t;
typedef struct { int event; int response; const char *info; } event_t;
typedef struct { int code; int response; char text[256]; } error_t;
typedef struct { const char *text; uint32_t size; uint64_t id; } message_t;
typedef struct { callbacks_t calls; pthread_t thread; int number; volatile int stop; } flow_t;

static int sessions, flows, acks;
static error_t error;
static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;

static void note(const char *what, const char *more) {
    pthread_mutex_lock(&lock);
    FILE *log = fopen(getenv("STAND_IN_LOG"), "a");
    fprintf(log, "%s %s\n", what, more);
    fclose(log);
    pthread_mutex_unlock(&lock);
}

static void note_all(const char *what, const char **properties) {
    for (; properties && properties[0]; properties += 2) {
        char line[512];
        snprintf(line, sizeof line, "%s=%s", properties[0], properties[1]);
        note(what, line);
    }
}

int solClient_initialize(int level, const char **properties) { return 0; }
error_t *solClient_getLastErrorInfo(void) { return &error; }
int solClient_context_create(const char **p, void **context, void *calls, size_t size) {
    *context = malloc(1);
    return size == 3 * sizeof(void *) ? 0 : -1;
}
int solClient_context_destroy(void **context) { free(*context); *context = 0; note("context", "destroyed"); return 0; }
int solClient_session_create(const char **p, void *context, void **session, callbacks_t *calls, size_t size) {
    if (size != sizeof(callbacks_t) || calls->old.function || !calls->events.function || !calls->messages.function) return -1;
    if (!sessions++) note_all("session", p);
    callbacks_t *own = malloc(sizeof *own);
    *own = *calls;
    *session = own;
    return 0;
}
int solClient_session_connect(void *session) {
    // The first try fails, as it does when the network is not up yet.
    if (sessions == 1) { strcpy(error.text, "Nobody is there"); return -1; }
    return 0;
}
int solClient_session_destroy(void **session) { free(*session); *session = 0; note("session", "destroyed"); return 0; }

static void *deliver(void *argument) {
    flow_t *flow = argument;
    FILE *file = fopen(getenv("STAND_IN_MESSAGES"), "r");
    char *line = 0;
    size_t room = 0;
    ssize_t length;
    for (uint64_t id = 1; !flow->stop && (length = getline(&line, &room, file)) > 0; id++) {
        message_t message = {line, (uint32_t)length, id * 1000 + flow->number};
        ((int (*)(void *, void *, void *))flow->calls.messages.function)(flow, &message, flow->calls.messages.user);
        usleep(1000);
    }
    free(line);
    fclose(file);
    if (flow->number == 1) {
        event_t lost = {1, 503, "Gone for lunch"};
        ((void (*)(void *, void *, void *))flow->calls.events.function)(flow, &lost, flow->calls.events.user);
    }
    return 0;
}

int solClient_session_createFlow(const char **p, void *session, void **out, callbacks_t *calls, size_t size) {
    if (size != sizeof(callbacks_t) || !calls->messages.function) return -1;
    if (!flows) note_all("flow", p);
    flow_t *flow = calloc(1, sizeof *flow);
    flow->calls = *calls;
    flow->number = ++flows;
    *out = flow;
    return pthread_create(&flow->thread, 0, deliver, flow);
}
int solClient_flow_destroy(void **out) {
    flow_t *flow = *out;
    flow->stop = 1;
    pthread_join(flow->thread, 0);
    free(flow);
    *out = 0;
    note("flow", "destroyed");
    return 0;
}
int solClient_flow_sendAck(void *flow, uint64_t id) {
    char line[64];
    snprintf(line, sizeof line, "%d:%llu", ++acks, (unsigned long long)id);
    note("ack", line);
    return 0;
}
int solClient_msg_getMsgId(message_t *message, uint64_t *id) { *id = message->id; return 0; }
int solClient_msg_getBinaryAttachmentString(message_t *message, const char **text) { return 5; }
int solClient_msg_getXmlPtr(message_t *message, const char **bytes, uint32_t *size) { return 5; }
int solClient_msg_getBinaryAttachmentPtr(message_t *message, const char **bytes, uint32_t *size) {
    *bytes = message->text;
    *size = message->size;
    return 0;
}
