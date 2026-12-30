#pragma once

/// One question as JSON (UTF-8), one answer as JSON. Give the answer back to ob_free.
char *ob_call(const char *question);
void ob_free(char *answer);
