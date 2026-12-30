#ifndef SHELL_START_H
#define SHELL_START_H

#include <sys/ioctl.h>
#include <sys/types.h>

/// Starts a program in a new terminal, with only that terminal open.
///
/// Returns 0 and fills in `terminal` and `programID`, or returns an error number from errno.h.
/// The program ends right away with exit code 127 if the system can't run it.
int startInNewTerminal(
    const char *path,
    const char *folder,
    char *const arguments[],
    char *const variables[],
    struct winsize *size,
    int *terminal,
    pid_t *programID
);

#endif
