#pragma once
#include <stdbool.h>

/// One question as JSON (UTF-8), one answer as JSON. Give the answer back to ob_free.
char *ob_call(const char *question);
void ob_free(char *answer);

/// How files in the shared folder are changed: the file, whether it goes, and the work with what it needs. It says whether the work was done.
void ob_coordinate(bool (*change)(const char *path, bool isDelete, void (*work)(void *), void *state));
