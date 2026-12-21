/* SPDX-License-Identifier: GPL-2.0-only OR MIT */
/* Included by aswf7_resume.c after aswf7_writer.h and string.h. */
#include "aswf7_metadata.h"
#include <math.h>
#include <stdlib.h>
#include <string.h>

typedef struct {
  byte_view p;
  size_t n, i;
} aswf7_jcur;

static void j_ws(aswf7_jcur *c) {
  while (c->i < c->n &&
         (byte_at(c->p, c->i) == ' ' || byte_at(c->p, c->i) == '\t' ||
          byte_at(c->p, c->i) == '\r' || byte_at(c->p, c->i) == '\n'))
    ++c->i;
}
static int j_hex(uint8_t x) {
  if (x >= '0' && x <= '9')
    return x - '0';
  if (x >= 'a' && x <= 'f')
    return x - 'a' + 10;
  if (x >= 'A' && x <= 'F')
    return x - 'A' + 10;
  return -1;
}
static int j_u16(aswf7_jcur *c, uint32_t *v) {
  unsigned k;
  uint32_t x = 0;
  if (c->n - c->i < 4)
    return 0;
  for (k = 0; k < 4; k++) {
    int h = j_hex(byte_at(c->p, c->i++));
    if (h < 0)
      return 0;
    x = (x << 4) | (unsigned)h;
  }
  *v = x;
  return 1;
}
static int j_utf8(aswf7_jcur *c) {
  uint8_t a = byte_at(c->p, c->i++);
  unsigned need;
  uint32_t x, min;
  if (a < 0x80)
    return a >= 0x20;
  if (a >= 0xc2 && a <= 0xdf) {
    need = 1;
    x = a & 31;
    min = 0x80;
  } else if (a >= 0xe0 && a <= 0xef) {
    need = 2;
    x = a & 15;
    min = 0x800;
  } else if (a >= 0xf0 && a <= 0xf4) {
    need = 3;
    x = a & 7;
    min = 0x10000;
  } else
    return 0;
  if (c->n - c->i < need)
    return 0;
  while (need--) {
    a = byte_at(c->p, c->i++);
    if ((a & 0xc0) != 0x80)
      return 0;
    x = (x << 6) | (a & 63);
  }
  return x >= min && x <= 0x10ffff && !(x >= 0xd800 && x <= 0xdfff);
}
static int j_string(aswf7_jcur *c, size_t *st, size_t *en) {
  if (c->i >= c->n || byte_at(c->p, c->i++) != '"')
    return 0;
  if (st)
    *st = c->i;
  while (c->i < c->n) {
    uint8_t x = byte_at(c->p, c->i++);
    if (x == '"') {
      if (en)
        *en = c->i - 1;
      return 1;
    }
    if (x == '\\') {
      uint32_t u, v;
      if (c->i >= c->n)
        return 0;
      x = byte_at(c->p, c->i++);
      if (x == '"' || x == '\\' || x == '/' || x == 'b' || x == 'f' ||
          x == 'n' || x == 'r' || x == 't')
        continue;
      if (x != 'u' || !j_u16(c, &u))
        return 0;
      if (u >= 0xd800 && u <= 0xdbff) {
        if (c->n - c->i < 6 || byte_at(c->p, c->i++) != '\\' ||
            byte_at(c->p, c->i++) != 'u' || !j_u16(c, &v) || v < 0xdc00 ||
            v > 0xdfff)
          return 0;
      } else if (u >= 0xdc00 && u <= 0xdfff)
        return 0;
    } else if (x < 0x20)
      return 0;
    else if (x >= 0x80) {
      --c->i;
      if (!j_utf8(c))
        return 0;
    }
  }
  return 0;
}
static int j_decode(aswf7_jcur *c, size_t s, size_t e, uint8_t *out, size_t cap,
                    size_t *len, uint32_t *hash) {
  size_t i = s, n = 0;
  uint32_t h = 2166136261u;
  while (i < e) {
    uint8_t bytes[4];
    size_t count = 0;
    if (byte_at(c->p, i) == '\\') {
      uint8_t x;
      uint32_t cp;
      aswf7_jcur q = *c;
      ++i;
      if (i >= e)
        return 0;
      x = byte_at(c->p, i++);
      if (x == 'u') {
        uint32_t lo;
        q.i = i;
        if (!j_u16(&q, &cp))
          return 0;
        i = q.i;
        if (cp >= 0xd800 && cp <= 0xdbff) {
          if (e - i < 6 || byte_at(c->p, i++) != '\\' ||
              byte_at(c->p, i++) != 'u')
            return 0;
          q.i = i;
          if (!j_u16(&q, &lo) || lo < 0xdc00 || lo > 0xdfff)
            return 0;
          i = q.i;
          cp = 0x10000 + ((cp - 0xd800) << 10) + (lo - 0xdc00);
        }
      } else
        switch (x) {
        case '"':
        case '\\':
        case '/':
          cp = x;
          break;
        case 'b':
          cp = 8;
          break;
        case 'f':
          cp = 12;
          break;
        case 'n':
          cp = 10;
          break;
        case 'r':
          cp = 13;
          break;
        case 't':
          cp = 9;
          break;
        default:
          return 0;
        }
      if (cp < 0x80) {
        bytes[0] = (uint8_t)cp;
        count = 1;
      } else if (cp < 0x800) {
        bytes[0] = (uint8_t)(0xc0 | (cp >> 6));
        bytes[1] = (uint8_t)(0x80 | (cp & 63));
        count = 2;
      } else if (cp < 0x10000) {
        bytes[0] = (uint8_t)(0xe0 | (cp >> 12));
        bytes[1] = (uint8_t)(0x80 | ((cp >> 6) & 63));
        bytes[2] = (uint8_t)(0x80 | (cp & 63));
        count = 3;
      } else {
        bytes[0] = (uint8_t)(0xf0 | (cp >> 18));
        bytes[1] = (uint8_t)(0x80 | ((cp >> 12) & 63));
        bytes[2] = (uint8_t)(0x80 | ((cp >> 6) & 63));
        bytes[3] = (uint8_t)(0x80 | (cp & 63));
        count = 4;
      }
    } else {
      /* j_string already validated the complete UTF-8 sequence. */
      bytes[0] = byte_at(c->p, i++);
      count = 1;
    }
    if (out) {
      if (count > cap - n)
        return -1;
      memcpy(out + n, bytes, count);
    }
    if (hash)
      for (size_t j = 0; j < count; ++j)
        h = (h ^ bytes[j]) * 16777619u;
    n += count;
  }
  if (hash)
    *hash = h;
  if (len)
    *len = n;
  return 1;
}
static int j_text(aswf7_jcur *c, size_t s, size_t e, uint8_t *out, size_t cap,
                  size_t *len) {
  return j_decode(c, s, e, out, cap, len, NULL);
}

static int j_ascii(aswf7_jcur *c, size_t s, size_t e, char *out, size_t cap,
                   size_t *len) {
  if (j_text(c, s, e, (uint8_t *)out, cap - 1, len) != 1)
    return 0;
  for (size_t i = 0; i < *len; ++i)
    if ((uint8_t)out[i] >= 128)
      return 0;
  out[*len] = 0;
  return 1;
}

static int j_eq(aswf7_jcur *c, size_t s, size_t e, const char *lit) {
  char text[32];
  size_t n;
  return j_ascii(c, s, e, text, sizeof text, &n) && n == strlen(lit) &&
         !memcmp(text, lit, n);
}

static int j_number(aswf7_jcur *c, size_t *st, size_t *en) {
  size_t i = c->i;
  if (st)
    *st = i;
  if (i < c->n && byte_at(c->p, i) == '-')
    i++;
  if (i >= c->n)
    return 0;
  if (byte_at(c->p, i) == '0')
    i++;
  else {
    if (byte_at(c->p, i) < '1' || byte_at(c->p, i) > '9')
      return 0;
    do {
      i++;
    } while (i < c->n && byte_at(c->p, i) >= '0' && byte_at(c->p, i) <= '9');
  }
  if (i < c->n && byte_at(c->p, i) == '.') {
    i++;
    if (i >= c->n || byte_at(c->p, i) < '0' || byte_at(c->p, i) > '9')
      return 0;
    do {
      i++;
    } while (i < c->n && byte_at(c->p, i) >= '0' && byte_at(c->p, i) <= '9');
  }
  if (i < c->n && (byte_at(c->p, i) == 'e' || byte_at(c->p, i) == 'E')) {
    i++;
    if (i < c->n && (byte_at(c->p, i) == '+' || byte_at(c->p, i) == '-'))
      i++;
    if (i >= c->n || byte_at(c->p, i) < '0' || byte_at(c->p, i) > '9')
      return 0;
    do {
      i++;
    } while (i < c->n && byte_at(c->p, i) >= '0' && byte_at(c->p, i) <= '9');
  }
  c->i = i;
  if (en)
    *en = i;
  return 1;
}
/* A syntax pass checks duplicate decoded keys. Child objects borrow the
 * unused part of the caller's table, released on return. A hash collision
 * rejects the input conservatively. Later schema passes only skip values. */
static int j_value_inner(aswf7_jcur *c, unsigned depth, aswf7_meta *meta,
                         size_t used) {
  size_t a, b;
  uint8_t x;
  j_ws(c);
  if (c->i >= c->n)
    return 0;
  x = byte_at(c->p, c->i);
  if (x == '"')
    return j_string(c, 0, 0);
  if (x == '{' || x == '[') {
    if (depth >= 16) return 0;
    uint8_t close = x == '{' ? '}' : ']';
    int object = x == '{';
    size_t first = used;
    c->i++;
    j_ws(c);
    if (c->i < c->n && byte_at(c->p, c->i) == close) {
      c->i++;
      return 1;
    }
    for (;;) {
      if (object) {
        if (!j_string(c, &a, &b))
          return 0;
        if (meta) {
          uint32_t key;
          if (!j_decode(c, a, b, NULL, 0, NULL, &key))
            return 0;
          if (used == sizeof meta->keys / sizeof meta->keys[0]) {
            meta->limit = 1;
            return 0;
          }
          for (size_t k = first; k < used; ++k)
            if (meta->keys[k] == key)
              return 0;
          meta->keys[used++] = key;
        }
        j_ws(c);
        if (c->i >= c->n || byte_at(c->p, c->i++) != ':')
          return 0;
      }
      if (!j_value_inner(c, depth + 1, meta, used))
        return 0;
      j_ws(c);
      if (c->i >= c->n)
        return 0;
      if (byte_at(c->p, c->i) == close) {
        c->i++;
        return 1;
      }
      if (byte_at(c->p, c->i++) != ',')
        return 0;
      j_ws(c);
    }
  }
  if (x == '-' || (x >= '0' && x <= '9'))
    return j_number(c, 0, 0);
  if (c->n - c->i >= 4 && equals(c->p, c->i, "true", 4)) {
    c->i += 4;
    return 1;
  }
  if (c->n - c->i >= 5 && equals(c->p, c->i, "false", 5)) {
    c->i += 5;
    return 1;
  }
  if (c->n - c->i >= 4 && equals(c->p, c->i, "null", 4)) {
    c->i += 4;
    return 1;
  }
  return 0;
}
static int j_uint(const uint8_t *p, size_t s, size_t e, uint32_t *out) {
  uint64_t v = 0;
  size_t i = s;
  if (!p || i == e)
    return 0;
  while (i < e) {
    uint8_t d = p[i++];
    if (d < '0' || d > '9' || v > 429496729u)
      return 0;
    v = v * 10 + d - '0';
    if (v > UINT32_MAX)
      return 0;
  }
  *out = (uint32_t)v;
  return 1;
}
static uint32_t j_hash_ascii(const char *s, size_t n) {
  uint32_t h = 2166136261u;
  size_t i;
  for (i = 0; i < n; i++)
    h = (h ^ (uint8_t)s[i]) * 16777619u;
  return h;
}
static int j_next_member_skip(aswf7_jcur *c, size_t *ks, size_t *ke, size_t *vs,
                              size_t *ve);
static int j_finite(aswf7_jcur *c, size_t s, size_t e, double *out) {
  char token[128];
  char *end;
  double v;
  size_t n = e - s;
  if (!n || n > 127)
    return 0;
  const uint8_t *raw = span(c->p, s, n);
  if (!raw)
    return 0;
  memcpy(token, raw, n);
  token[n] = 0;
  v = strtod(token, &end);
  if (end != token + n || !isfinite(v))
    return 0;
  *out = v == 0.0 ? 0.0 : v;
  return 1;
}
static int j_telemetry(aswf7_meta *meta, byte_view raw, size_t len,
                       aswf7_resume_state *state) {
  aswf7_jcur c;
  size_t ks, ke, vs, ve;
  unsigned found = 0;
  aswf7_jcur validation;
  validation.p = raw;
  validation.n = len;
  validation.i = 0;
  meta->limit = 0;
  if (!j_value_inner(&validation, 0, meta, 0))
    return meta->limit ? ASWF7_E_UNSUPPORTED : ASWF7_E_FORMAT;
  j_ws(&validation);
  if (validation.i != len)
    return ASWF7_E_FORMAT;
  c.p = raw;
  c.n = len;
  c.i = 0;
  j_ws(&c);
  if (c.i >= len || byte_at(raw, c.i++) != '{')
    return ASWF7_E_FORMAT;
  j_ws(&c);
  while (c.i < len && byte_at(raw, c.i) != '}') {
    uint8_t name[128], unit[128];
    size_t nn, un;
    aswf7_jcur q;
    double value;
    int have_value = 0, have_unit = 0;
    if (!j_next_member_skip(&c, &ks, &ke, &vs, &ve))
      return ASWF7_E_FORMAT;
    {
      int r = j_text(&c, ks, ke, name, sizeof(name), &nn);
      if (r <= 0 || nn == 0)
        return ASWF7_E_UNSUPPORTED;
    }
    {
      unsigned i;
      uint32_t h = j_hash_ascii((const char *)name, nn);
      for (i = 0; i < meta->private_name_count; i++)
        if (meta->private_name_hash[i] == h)
          return ASWF7_E_FORMAT;
    }
    q = c;
    q.i = vs;
    j_ws(&q);
    if (q.i >= ve || byte_at(raw, q.i++) != '{')
      return ASWF7_E_FORMAT;
    j_ws(&q);
    while (q.i < ve && byte_at(raw, q.i) != '}') {
      size_t a, b, x, y;
      if (!j_next_member_skip(&q, &a, &b, &x, &y))
        return ASWF7_E_FORMAT;
      if (j_eq(&q, a, b, "value")) {
        if (have_value++ || !j_finite(&q, x, y, &value))
          return ASWF7_E_FORMAT;
      } else if (j_eq(&q, a, b, "unit")) {
        aswf7_jcur u = q;
        size_t us, ue;
        int r;
        if (have_unit++ || byte_at(raw, x) != '"')
          return ASWF7_E_FORMAT;
        u.i = x;
        if (!j_string(&u, &us, &ue))
          return ASWF7_E_FORMAT;
        r = j_text(&u, us, ue, unit, sizeof(unit), &un);
        if (r <= 0 || !un)
          return ASWF7_E_UNSUPPORTED;
      }
      q.i = y;
      j_ws(&q);
      if (q.i < ve && byte_at(raw, q.i) == ',') {
        q.i++;
        j_ws(&q);
      } else
        break;
    }
    if (q.i >= ve || byte_at(raw, q.i) != '}' || !have_value || !have_unit)
      return ASWF7_E_FORMAT;
    if (nn == sizeof("org.example.pressure.v1") - 1 &&
        !memcmp(name, "org.example.pressure.v1", nn) &&
        (un != 2 || memcmp(unit, "Pa", 2)))
      return ASWF7_E_FORMAT;
    {
      int r = record_sensor(state, name, nn, unit, un, meta);
      if (r != ASWF7_OK)
        return r == ASWF7_E_UNSUPPORTED ? r : ASWF7_E_FORMAT;
    }
    ++found;
    c.i = ve;
    j_ws(&c);
    if (c.i < len && byte_at(raw, c.i) == ',') {
      c.i++;
      j_ws(&c);
    } else
      break;
  }
  if (c.i >= len || byte_at(raw, c.i++) != '}' || !found)
    return ASWF7_E_FORMAT;
  j_ws(&c);
  return c.i == len ? ASWF7_OK : ASWF7_E_FORMAT;
}
static int j_next_member_skip(aswf7_jcur *c, size_t *ks, size_t *ke, size_t *vs,
                              size_t *ve) {
  j_ws(c);
  if (c->i >= c->n || byte_at(c->p, c->i++) != '"')
    return 0;
  --c->i;
  if (!j_string(c, ks, ke))
    return 0;
  j_ws(c);
  if (c->i >= c->n || byte_at(c->p, c->i++) != ':')
    return 0;
  j_ws(c);
  *vs = c->i;
  if (!j_value_inner(c, 0, NULL, 0))
    return 0;
  *ve = c->i;
  return 1;
}
static int j_calibration(aswf7_jcur *c, size_t start, size_t end) {
  size_t i = start, count = 0, a, b;
  double value;
  aswf7_jcur q = *c;
  if (i >= end || byte_at(c->p, i++) != '[')
    return ASWF7_E_FORMAT;
  q.i = i;
  j_ws(&q);
  i = q.i;
  while (i < end && byte_at(c->p, i) != ']') {
    q.i = i;
    if (!j_number(&q, &a, &b) || !j_finite(&q, a, b, &value))
      return ASWF7_E_FORMAT;
    if (++count > 33)
      return ASWF7_E_FORMAT;
    i = b;
    q.i = i;
    j_ws(&q);
    i = q.i;
    if (i < end && byte_at(c->p, i) == ',') {
      ++i;
      q.i = i;
      j_ws(&q);
      i = q.i;
      if (i >= end || byte_at(c->p, i) == ']')
        return ASWF7_E_FORMAT;
    } else
      break;
  }
  if (!count || i >= end || byte_at(c->p, i) != ']' || i + 1 != end)
    return ASWF7_E_FORMAT;
  return ASWF7_OK;
}
static int j_decimal_string(aswf7_jcur *c, size_t start, size_t end,
                            int signed_value) {
  char text[32];
  size_t n, i;
  uint64_t value = 0, limit;
  if (!j_ascii(c, start, end, text, sizeof(text), &n) || !n)
    return ASWF7_E_FORMAT;
  i = 0;
  if (signed_value && text[0] == '-') {
    i = 1;
    if (i == n)
      return ASWF7_E_FORMAT;
  }
  if (text[i] == '0' && (n - i != 1 || i))
    return ASWF7_E_FORMAT;
  limit = signed_value ? UINT64_C(9223372036854775807) : UINT64_MAX;
  for (; i < n; i++) {
    unsigned d;
    if (text[i] < '0' || text[i] > '9')
      return ASWF7_E_FORMAT;
    d = (unsigned)(text[i] - '0');
    if (value > (limit - d) / 10)
      return ASWF7_E_FORMAT;
    value = value * 10 + d;
  }
  if (signed_value && text[0] == '-' && !value)
    return ASWF7_E_FORMAT;
  return ASWF7_OK;
}
static int j_parse_grids(aswf7_meta *meta, aswf7_jcur *c, size_t start,
                         size_t end) {
  aswf7_jcur q = *c;
  size_t key_s, key_e, val_s, val_e;
  uint32_t gid;
  q.i = start;
  j_ws(&q);
  if (q.i >= end || byte_at(q.p, q.i++) != '{')
    return ASWF7_E_FORMAT;
  j_ws(&q);
  if (q.i < end && byte_at(q.p, q.i) == '}')
    return ASWF7_OK;
  for (;;) {
    char key[4];
    size_t key_len;
    uint32_t channels = 0;
    int have_channels = 0;
    aswf7_jcur d;
    if (!j_next_member_skip(&q, &key_s, &key_e, &val_s, &val_e) ||
        !j_ascii(&q, key_s, key_e, key, sizeof(key), &key_len) || !key_len ||
        key_len > 3 || !j_uint((const uint8_t *)key, 0, key_len, &gid) ||
        gid < 1 || gid > 254)
      return ASWF7_E_FORMAT;
    if ((key_len > 1 && key[0] == '0') || meta->grid_channels[gid])
      return ASWF7_E_FORMAT;
    d = q;
    d.i = val_s;
    j_ws(&d);
    if (d.i >= val_e || byte_at(d.p, d.i++) != '{')
      return ASWF7_E_FORMAT;
    j_ws(&d);
    if (d.i < val_e && byte_at(d.p, d.i) == '}')
      return ASWF7_E_FORMAT;
    for (;;) {
      size_t a, b, x, y;
      if (!j_next_member_skip(&d, &a, &b, &x, &y))
        return ASWF7_E_FORMAT;
      if (j_eq(&d, a, b, "channels")) {
        if (have_channels++ || y - x > 10 ||
            !j_uint(span(d.p, x, y - x), 0, y - x, &channels) || channels < 1 ||
            channels > 65536)
          return ASWF7_E_FORMAT;
      } else if (j_eq(&d, a, b, "calibration")) {
        int r = j_calibration(&d, x, y);
        if (r != ASWF7_OK)
          return r;
      }
      d.i = y;
      j_ws(&d);
      if (d.i < val_e && byte_at(d.p, d.i) == ',') {
        d.i++;
        j_ws(&d);
        continue;
      }
      break;
    }
    if (d.i >= val_e || byte_at(d.p, d.i) != '}' || !have_channels)
      return ASWF7_E_FORMAT;
    meta->grid_channels[gid] = channels;
    q.i = val_e;
    j_ws(&q);
    if (q.i < end && byte_at(q.p, q.i) == ',') {
      q.i++;
      j_ws(&q);
      continue;
    }
    break;
  }
  return q.i < end && byte_at(q.p, q.i) == '}' ? ASWF7_OK : ASWF7_E_FORMAT;
}
static int parse_metadata(aswf7_meta *meta, byte_view json, size_t len,
                          uint32_t channels) {
  aswf7_jcur c;
  size_t ks, ke, vs, ve;
  int have_kind = 0, have_source = 0, have_rid = 0;
  int is_export = 0, recovered = 0, reason = 0;
  if (!meta || !json.window || !channels || len > (1u << 20))
    return ASWF7_E_FORMAT;
  {
    aswf7_jcur validation;
    validation.p = json;
    validation.n = len;
    validation.i = 0;
    meta->limit = 0;
    if (!j_value_inner(&validation, 0, meta, 0))
      return meta->limit ? ASWF7_E_UNSUPPORTED : ASWF7_E_FORMAT;
    j_ws(&validation);
    if (validation.i != len)
      return ASWF7_E_FORMAT;
  }
  memset(meta, 0, sizeof(*meta));
  meta->grid_channels[0] = channels;
  c.p = json;
  c.n = len;
  c.i = 0;
  j_ws(&c);
  if (c.i >= len || byte_at(json, c.i++) != '{')
    return ASWF7_E_FORMAT;
  j_ws(&c);
  while (c.i < len && byte_at(json, c.i) != '}') {
    if (!j_next_member_skip(&c, &ks, &ke, &vs, &ve))
      return ASWF7_E_FORMAT;
    if (j_eq(&c, ks, ke, "kind")) {
      if (have_kind++ || byte_at(json, vs) != '"')
        return ASWF7_E_FORMAT;
      {
        aswf7_jcur q = c;
        q.i = vs;
        size_t a, b;
        if (!j_string(&q, &a, &b))
          return ASWF7_E_FORMAT;
        meta->segment = j_eq(&q, a, b, "segment");
        is_export = j_eq(&q, a, b, "export");
        if (!meta->segment && !is_export && !j_eq(&q, a, b, "stitched"))
          return ASWF7_E_FORMAT;
      }
    } else if (j_eq(&c, ks, ke, "source")) {
      if (have_source++ || byte_at(json, vs) != '"')
        return ASWF7_E_FORMAT;
      {
        aswf7_jcur q = c;
        q.i = vs;
        size_t a, b;
        if (!j_string(&q, &a, &b))
          return ASWF7_E_FORMAT;
        meta->source_aswf6 = j_eq(&q, a, b, "aswf6");
        if (!meta->source_aswf6 && !j_eq(&q, a, b, "native") &&
            !j_eq(&q, a, b, "atom3") && !j_eq(&q, a, b, "rc-ios") &&
            !j_eq(&q, a, b, "rc-android"))
          return ASWF7_E_FORMAT;
      }
    } else if (j_eq(&c, ks, ke, "record_id")) {
      char id[33];
      size_t z;
      aswf7_jcur q = c;
      size_t a, b;
      if (have_rid++ || byte_at(json, vs) != '"')
        return ASWF7_E_FORMAT;
      q.i = vs;
      if (!j_string(&q, &a, &b) || !j_ascii(&q, a, b, id, sizeof(id), &z) ||
          z != 32)
        return ASWF7_E_FORMAT;
      for (z = 0; z < 32; z++)
        if (!((id[z] >= '0' && id[z] <= '9') || (id[z] >= 'a' && id[z] <= 'f')))
          return ASWF7_E_FORMAT;
    } else if (j_eq(&c, ks, ke, "title") || j_eq(&c, ks, ke, "model") ||
               j_eq(&c, ks, ke, "serial")) {
      aswf7_jcur q = c;
      size_t a, b;
      if (byte_at(json, vs) != '"')
        return ASWF7_E_FORMAT;
      q.i = vs;
      if (!j_string(&q, &a, &b))
        return ASWF7_E_FORMAT;
    } else if (j_eq(&c, ks, ke, "base_us") || j_eq(&c, ks, ke, "start")) {
      aswf7_jcur q = c;
      size_t a, b;
      if (byte_at(json, vs) != '"')
        return ASWF7_E_FORMAT;
      q.i = vs;
      if (!j_string(&q, &a, &b) ||
          j_decimal_string(&q, a, b, j_eq(&c, ks, ke, "start")) != ASWF7_OK)
        return ASWF7_E_FORMAT;
    } else if (j_eq(&c, ks, ke, "recovered")) {
      if (ve - vs != 4 || !equals(json, vs, "true", 4))
        return ASWF7_E_FORMAT;
      recovered = 1;
    } else if (j_eq(&c, ks, ke, "recovery_reason")) {
      if (byte_at(json, vs) != '"' || ve - vs <= 2)
        return ASWF7_E_FORMAT;
      reason = 1;
    } else if (j_eq(&c, ks, ke, "aswt_hex")) {
      return ASWF7_E_UNSUPPORTED;
    } else if (j_eq(&c, ks, ke, "original")) {
      if (byte_at(json, vs) != '{')
        return ASWF7_E_FORMAT;
    } else if (j_eq(&c, ks, ke, "calibration")) {
      int r = j_calibration(&c, vs, ve);
      if (r != ASWF7_OK)
        return r;
    } else if (j_eq(&c, ks, ke, "grids")) {
      int r = j_parse_grids(meta, &c, vs, ve);
      if (r != ASWF7_OK)
        return r;
    } else if (j_eq(&c, ks, ke, "fields")) {
      aswf7_jcur q = c;
      size_t fks, fke, fvs, fve;
      q.i = vs;
      j_ws(&q);
      if (q.i >= ve || byte_at(json, q.i++) != '{')
        return ASWF7_E_FORMAT;
      j_ws(&q);
      if (q.i < ve && byte_at(json, q.i) == '}') {
      } else
        for (;;) {
          uint32_t id, hash;
          char key[8];
          uint8_t name[128];
          size_t kl, nl;
          unsigned h;
          int decoded;
          if (!j_next_member_skip(&q, &fks, &fke, &fvs, &fve) ||
              !j_ascii(&q, fks, fke, key, sizeof(key), &kl) || kl != 5 ||
              !j_uint((const uint8_t *)key, 0, kl, &id) || id < 16384 ||
              id > 32767 || byte_at(json, fvs) != '"')
            return ASWF7_E_FORMAT;
          {
            aswf7_jcur x = q;
            size_t a, b;
            x.i = fvs;
            if (!j_string(&x, &a, &b))
              return ASWF7_E_FORMAT;
            decoded = j_text(&x, a, b, name, sizeof(name), &nl);
          }
          if (decoded <= 0 || !nl)
            return ASWF7_E_UNSUPPORTED;
          if (meta->private_name_count >=
              sizeof meta->private_ids / sizeof meta->private_ids[0])
            return ASWF7_E_UNSUPPORTED;
          hash = j_hash_ascii((const char *)name, nl);
          for (h = 0; h < meta->private_name_count; h++)
            if (meta->private_name_hash[h] == hash ||
                meta->private_ids[h] == id)
              return ASWF7_E_FORMAT;
          if (nl == sizeof("org.example.humidity.v1") - 1 &&
              !memcmp(name, "org.example.humidity.v1", nl))
            meta->humidity_id = (uint16_t)id;
          meta->private_ids[meta->private_name_count] = (uint16_t)id;
          meta->private_name_hash[meta->private_name_count++] = hash;
          q.i = fve;
          j_ws(&q);
          if (q.i < ve && byte_at(json, q.i) == ',') {
            q.i++;
            j_ws(&q);
            continue;
          }
          break;
        }
    }
    c.i = ve;
    j_ws(&c);
    if (c.i < len && byte_at(json, c.i) == ',') {
      c.i++;
      j_ws(&c);
      if (c.i < len && byte_at(json, c.i) == '}')
        return ASWF7_E_FORMAT;
    } else
      break;
  }
  if (c.i >= len || byte_at(json, c.i++) != '}')
    return ASWF7_E_FORMAT;
  j_ws(&c);
  if (c.i != len || !have_kind || !have_source || !have_rid)
    return ASWF7_E_FORMAT;
  if (recovered != reason || (recovered && !is_export))
    return ASWF7_E_FORMAT;
  if (meta->source_aswf6)
    return ASWF7_E_UNSUPPORTED;
  return ASWF7_OK;
}

#if ASWF7_FORMAT_MAJOR == 8
#include "aswf8_fields.h"
#endif
static int parse_fields(aswf7_meta *meta, byte_view tlv, size_t len, uint64_t duration,
                        unsigned grid, uint64_t index, uint32_t *channels,
                        aswf7_resume_state *state) {
  size_t p = 0;
  unsigned last = 0;
  uint32_t n, sat_ch = 0;
  int inline_seen = 0, field4 = 0, field10 = 0;
#if ASWF7_FORMAT_MAJOR == 8
  uint32_t seen = 0, positive = 0;
#else
  (void)duration;
#endif
  uint16_t flags = 0;
  if (!meta || (!tlv.window && len) || !channels || grid > 255)
    return ASWF7_E_FORMAT;
  n = grid == 255 ? 0 : meta->grid_channels[grid];
  while (p < len) {
    unsigned tag, id;
    uint16_t z;
    if (len - p < 4)
      return ASWF7_E_FORMAT;
    tag = byte_at(tlv, p) | ((unsigned)byte_at(tlv, p + 1) << 8);
    z = (uint16_t)(byte_at(tlv, p + 2) | ((unsigned)byte_at(tlv, p + 3) << 8));
    p += 4;
    id = tag & 0x7fff;
    if (!id || id <= last || z > len - p)
      return ASWF7_E_FORMAT;
    last = id;
    if (id >= 16384) {
      unsigned i = 0;
      while (i < meta->private_name_count && meta->private_ids[i] != id)
        ++i;
      if (i == meta->private_name_count)
        return ASWF7_E_FORMAT;
      if (id == meta->humidity_id &&
          (z != 2 || (byte_at(tlv, p) | (unsigned)byte_at(tlv, p + 1) << 8) > 10000))
        return ASWF7_E_FORMAT;
    }
    if (id >= 1 && id <= 7 &&
        z != (id == 1              ? 16
              : id == 2 || id == 3 ? 4
              : id == 4            ? 8
              : id == 5 || id == 7 ? 8
                                   : 20))
      return ASWF7_E_FORMAT;
    if (id == 6)
      return ASWF7_E_UNSUPPORTED;
    if (id == 8) {
      int r;
      if (tag != 8 || !z)
        return ASWF7_E_FORMAT;
      r = j_telemetry(meta, subview(tlv, p), z, state);
      if (r != ASWF7_OK)
        return r;
    }
    if (id == 9) {
      unsigned k;
      if (tag != 0x8009 || grid != 255 || z < 5)
        return ASWF7_E_FORMAT;
      n = (uint32_t)byte_at(tlv, p) | ((uint32_t)byte_at(tlv, p + 1) << 8) |
          ((uint32_t)byte_at(tlv, p + 2) << 16) |
          ((uint32_t)byte_at(tlv, p + 3) << 24);
      k = byte_at(tlv, p + 4);
      if (!n || n > 65536 || k > 33 || z != 5 + 8 * k)
        return ASWF7_E_FORMAT;
      for (k = 0; k < byte_at(tlv, p + 4); k++) {
        uint64_t bits = 0;
        double d;
        unsigned j;
        for (j = 0; j < 8; j++)
          bits |= (uint64_t)byte_at(tlv, p + 5 + k * 8 + j) << (8 * j);
        memcpy(&d, &bits, 8);
        if (!isfinite(d))
          return ASWF7_E_FORMAT;
      }
      inline_seen = 1;
    }
    if (id == 10) {
      uint32_t wide;
      if (tag != 0x800a || z != 10)
        return ASWF7_E_FORMAT;
      flags =
          (uint16_t)(byte_at(tlv, p) | ((unsigned)byte_at(tlv, p + 1) << 8));
      wide = (uint32_t)byte_at(tlv, p + 2) |
             ((uint32_t)byte_at(tlv, p + 3) << 8) |
             ((uint32_t)byte_at(tlv, p + 4) << 16) |
             ((uint32_t)byte_at(tlv, p + 5) << 24);
      if (wide != 65536)
        return ASWF7_E_FORMAT;
      sat_ch = 65536;
      field10 = 1;
    }
    if (id == 4) {
      flags =
          (uint16_t)(byte_at(tlv, p) | ((unsigned)byte_at(tlv, p + 1) << 8));
      sat_ch = (uint16_t)(byte_at(tlv, p + 2) |
                          ((unsigned)byte_at(tlv, p + 3) << 8));
      field4 = 1;
    }
#if ASWF7_FORMAT_MAJOR == 8
    if (id >= 11 && id <= 20) {
      uint8_t buf[8];
      if (z > sizeof buf || (id == 12 && !duration)) return ASWF7_E_FORMAT;
      for (unsigned j = 0; j < z; j++) buf[j] = byte_at(tlv, p+j);
      if (!aswf8_field_value(id, buf, z, &seen, &positive)) return ASWF7_E_FORMAT;
    }
    if (id == 1) seen |= 1u << 1;
#endif
    if (id == 1) {
      double lat, lon;
      uint64_t a = 0, b = 0;
      unsigned j;
      for (j = 0; j < 8; j++) {
        a |= (uint64_t)byte_at(tlv, p + j) << (8 * j);
        b |= (uint64_t)byte_at(tlv, p + 8 + j) << (8 * j);
      }
      memcpy(&lat, &a, 8);
      memcpy(&lon, &b, 8);
      if (!isfinite(lat) || !isfinite(lon) || fabs(lat) > 90 || fabs(lon) > 180)
        return ASWF7_E_FORMAT;
    }
    if (id == 2 || id == 3) {
      float f;
      uint32_t u = (uint32_t)byte_at(tlv, p) |
                   ((uint32_t)byte_at(tlv, p + 1) << 8) |
                   ((uint32_t)byte_at(tlv, p + 2) << 16) |
                   ((uint32_t)byte_at(tlv, p + 3) << 24);
      memcpy(&f, &u, 4);
#if ASWF7_FORMAT_MAJOR == 8
      if (id == 2 && f > 0) positive |= 1u << 2;
#endif
      if (!isfinite(f) || (id == 2 && f < 0))
        return ASWF7_E_FORMAT;
    }
    if (id == 5) {
      uint64_t v = 0;
      unsigned j;
      for (j = 0; j < 8; j++)
        v |= (uint64_t)byte_at(tlv, p + j) << (8 * j);
      if (v == UINT64_C(0x8000000000000000))
        return ASWF7_E_FORMAT;
    }
    if (tag & 0x8000) {
      if (id != 9 && id != 10)
        return ASWF7_E_UNSUPPORTED;
    }
    p += z;
  }
#if ASWF7_FORMAT_MAJOR == 8
  if (!aswf8_field_links(seen, positive)) return ASWF7_E_FORMAT;
#endif
  if ((grid == 255) != inline_seen || !n || (field4 && field10) ||
      ((field4 || field10) && sat_ch > n) ||
      (meta->segment && index > 0 && (flags & 0x00b0u)))
    return ASWF7_E_FORMAT;
  if (field10 && n != 65536)
    return ASWF7_E_FORMAT;
  *channels = n;
  return ASWF7_OK;
}
