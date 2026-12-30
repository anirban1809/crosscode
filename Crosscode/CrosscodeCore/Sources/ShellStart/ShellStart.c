// This is C because of what forkpty does: it makes a copy of the whole app that has only
// one thread. If another thread was holding a lock at that moment, the lock stays closed
// forever in the copy. Swift can take locks behind the scenes, so the copy could hang.

#include "ShellStart.h"

#include <errno.h>
#include <pthread.h>
#include <signal.h>
#include <spawn.h>
#include <unistd.h>
#include <util.h>

// Shells use this code too when they can't run a program.
static const int PROGRAM_NOT_STARTED = 127;

// macOS sometimes fails to make a terminal when two threads ask for one at the same time.
static pthread_mutex_t oneAtATime = PTHREAD_MUTEX_INITIALIZER;

static int prepareAttributes(posix_spawnattr_t *attributes) {
    sigset_t allSignals;
    sigset_t noSignals;
    sigfillset(&allSignals);
    sigemptyset(&noSignals);

    // SETEXEC: become the program, instead of starting another process.
    // CLOEXEC_DEFAULT: the program gets none of the files that the app has open.
    // The other two undo the app's own choices about signals.
    short flags = POSIX_SPAWN_SETEXEC | POSIX_SPAWN_CLOEXEC_DEFAULT
        | POSIX_SPAWN_SETSIGDEF | POSIX_SPAWN_SETSIGMASK;

    int problem = posix_spawnattr_setflags(attributes, flags);
    if (problem == 0) {
        problem = posix_spawnattr_setsigdefault(attributes, &allSignals);
    }
    if (problem == 0) {
        problem = posix_spawnattr_setsigmask(attributes, &noSignals);
    }
    return problem;
}

static int prepareFiles(posix_spawn_file_actions_t *files, const char *folder) {
    int problem = posix_spawn_file_actions_addchdir_np(files, folder);
    // Input, output and errors. forkpty connects these to the new terminal.
    for (int fileNumber = STDIN_FILENO; fileNumber <= STDERR_FILENO; fileNumber++) {
        if (problem == 0) {
            problem = posix_spawn_file_actions_addinherit_np(files, fileNumber);
        }
    }
    return problem;
}

int startInNewTerminal(
    const char *path,
    const char *folder,
    char *const arguments[],
    char *const variables[],
    struct winsize *size,
    int *terminal,
    pid_t *programID
) {
    posix_spawnattr_t attributes;
    int problem = posix_spawnattr_init(&attributes);
    if (problem != 0) {
        return problem;
    }
    posix_spawn_file_actions_t files;
    problem = posix_spawn_file_actions_init(&files);
    if (problem != 0) {
        posix_spawnattr_destroy(&attributes);
        return problem;
    }

    problem = prepareAttributes(&attributes);
    if (problem == 0) {
        problem = prepareFiles(&files, folder);
    }
    if (problem == 0) {
        pthread_mutex_lock(&oneAtATime);
        pid_t newID = forkpty(terminal, NULL, NULL, size);
        if (newID == 0) {
            // This is the copy. Everything is ready, so it needs nothing that could be locked.
            posix_spawn(NULL, path, &files, &attributes, arguments, variables);
            _exit(PROGRAM_NOT_STARTED);
        }
        if (newID < 0) {
            problem = errno;
        }
        pthread_mutex_unlock(&oneAtATime);
        *programID = newID;
    }

    posix_spawn_file_actions_destroy(&files);
    posix_spawnattr_destroy(&attributes);
    return problem;
}
