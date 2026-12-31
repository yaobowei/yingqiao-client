#pragma once
#include <stdint.h>
#ifdef _WIN32
#define RC_API __declspec(dllexport)
#else
#define RC_API __attribute__((visibility("default")))
#endif
#ifdef __cplusplus
extern "C" {
#endif

enum rc_kind { RC_JOIN=1, RC_DECISION=2, RC_JPEG=3, RC_INPUT=4, RC_PING=5, RC_VIEW_ONLY=6, RC_RELEASE=7, RC_CURSOR=8 };
enum rc_action { RC_MOVE=1, RC_LEFT_DOWN=2, RC_LEFT_UP=3, RC_RIGHT_DOWN=4,
                 RC_RIGHT_UP=5, RC_WHEEL=6, RC_KEY_DOWN=7, RC_KEY_UP=8 };

// v1: caller retains all buffers. 1 = valid, 0 = invalid.
RC_API uint32_t rc_version(void);
RC_API int rc_write_header(uint8_t *dst, uint32_t size, uint8_t kind, uint32_t length);
RC_API int rc_read_header(const uint8_t *src, uint32_t size, uint8_t *kind, uint32_t *length);
RC_API int rc_valid_input(uint8_t action, uint16_t x, uint16_t y, int16_t value);
#ifdef __cplusplus
}
#endif
