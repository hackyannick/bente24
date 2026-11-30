/* Bibi PBA – SHA-256, HMAC-SHA256, PBKDF2-HMAC-SHA256 (portabel: UEFI + Host) */
#ifndef BIBI_CRYPTO_H
#define BIBI_CRYPTO_H
#include <stdint.h>
#include <stddef.h>

typedef struct {
    uint32_t h[8];
    uint64_t len;      /* verarbeitete Bytes */
    uint8_t  buf[64];
    size_t   buflen;
} sha256_ctx;

void sha256_init(sha256_ctx *c);
void sha256_update(sha256_ctx *c, const uint8_t *data, size_t n);
void sha256_final(sha256_ctx *c, uint8_t out[32]);
void sha256(const uint8_t *data, size_t n, uint8_t out[32]);

void hmac_sha256(const uint8_t *key, size_t keylen, const uint8_t *msg, size_t msglen, uint8_t out[32]);

/* PBKDF2-HMAC-SHA256; dklen beliebig. */
void pbkdf2_sha256(const uint8_t *pw, size_t pwlen, const uint8_t *salt, size_t saltlen,
                   uint32_t iterations, uint8_t *out, size_t dklen);

/* Konstantzeit-Vergleich, 1 = gleich */
int ct_equal(const uint8_t *a, const uint8_t *b, size_t n);

/* Speicher sicher löschen */
void secure_zero(void *p, size_t n);
#endif
