#include "remote_core.h"

namespace {
constexpr bool valid_size(uint8_t kind, uint32_t size) {
    switch (kind) {
        case RC_JOIN: return size == 21;
        case RC_DECISION: return size == 1;
        case RC_JPEG: return size >= 4 && size <= 4u*1024*1024;
        case RC_INPUT: return size == 7;
        case RC_CURSOR: return size == 5;
        case RC_PING: case RC_VIEW_ONLY: case RC_RELEASE: return size == 0;
        default: return false;
    }
}
// Windows virtual keys on the v1 Windows-to-Windows link. No system/SAS hotkeys.
constexpr bool regular_key(int16_t key) {
    return key == 8 || key == 9 || key == 13 || key == 16 || key == 17 || key == 27 ||
           (key >= 32 && key <= 40) || key == 45 || key == 46 ||
           (key >= 48 && key <= 57) || (key >= 65 && key <= 90) ||
           (key >= 96 && key <= 122) || (key >= 160 && key <= 163) ||
           (key >= 186 && key <= 192) || (key >= 219 && key <= 222);
}
}

uint32_t rc_version() { return 1; }

int rc_write_header(uint8_t *dst, uint32_t size, uint8_t kind, uint32_t length) {
    if (!dst || size != 8 || !valid_size(kind, length)) return 0;
    dst[0]='Y'; dst[1]='Q'; dst[2]=1; dst[3]=kind;
    for (int i=0; i!=4; ++i) dst[4+i]=uint8_t(length >> (24-8*i));
    return 1;
}

int rc_read_header(const uint8_t *src, uint32_t size, uint8_t *kind, uint32_t *length) {
    if (!src || !kind || !length || size!=8 || src[0]!='Y' || src[1]!='Q' || src[2]!=1) return 0;
    uint32_t n=0;
    for (int i=4; i!=8; ++i) n=(n << 8) | src[i];
    if (!valid_size(src[3], n)) return 0;
    *kind=src[3]; *length=n;
    return 1;
}

int rc_valid_input(uint8_t action, uint16_t x, uint16_t y, int16_t value) {
    switch (action) {
        case RC_MOVE: case RC_LEFT_DOWN: case RC_LEFT_UP: case RC_RIGHT_DOWN: case RC_RIGHT_UP:
            return value == 0;
        case RC_WHEEL: return value != 0 && value >= -1200 && value <= 1200;
        case RC_KEY_DOWN: case RC_KEY_UP: return x == 0 && y == 0 && regular_key(value);
        default: return 0;
    }
}
