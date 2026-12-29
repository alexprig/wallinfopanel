#include "Config.h"

#include <stdarg.h>
#include <stdio.h>
#include <string.h>

#include "Params.h"

namespace walli
{

  namespace
  {

    constexpr const char *kMasked = "***";

    __attribute__((format(printf, 3, 4)))
    bool fail(ConfigError &err, const char *field, const char *fmt, ...)
    {
      err.field = field;
      va_list args;
      va_start(args, fmt);
      vsnprintf(err.msg, sizeof err.msg, fmt, args);
      va_end(args);
      return false;
    }

    // Copy a JSON string into a fixed buffer. Absent key → untouched.
    // Wrong type, too long or an embedded NUL (would silently truncate) → error.
    bool copyString(JsonVariantConst v, char *dst, size_t cap, const char *field, ConfigError &err)
    {
      if (v.isNull())
        return true;
      if (!v.is<const char *>())
        return fail(err, field, "must be a string");
      const JsonString s = v.as<JsonString>();
      const size_t len = s.size();
      if (len >= cap)
        return fail(err, field, "too long (max %u bytes)", unsigned(cap - 1));
      if (memchr(s.c_str(), '\0', len) != nullptr)
        return fail(err, field, "must not contain a NUL character");
      memcpy(dst, s.c_str(), len);
      dst[len] = '\0';
      return true;
    }

    // Secrets: absent, "" or "***" keep the stored value.
    bool copySecret(JsonVariantConst v, char *dst, size_t cap, const char *field, ConfigError &err)
    {
      if (v.isNull())
        return true;
      if (!v.is<const char *>())
        return fail(err, field, "must be a string");
      const JsonString s = v.as<JsonString>();
      if (s.size() == 0 || strcmp(s.c_str(), kMasked) == 0)
        return true;
      return copyString(v, dst, cap, field, err);
    }

    bool copyUInt(JsonVariantConst v, uint32_t &dst, const char *field, ConfigError &err)
    {
      if (v.isNull())
        return true;
      if (!v.is<uint32_t>())
        return fail(err, field, "must be a non-negative integer");
      dst = v.as<uint32_t>();
      return true;
    }

    bool inRange(size_t len, size_t lo, size_t hi) { return len >= lo && len <= hi; }

  } // namespace

  bool ipv4Valid(const char *text)
  {
    if (text == nullptr || *text == '\0')
      return false;
    const char *p = text;
    for (int part = 0; part < 4; ++part)
    {
      if (*p < '0' || *p > '9')
        return false;
      int value = 0;
      int digits = 0;
      while (*p >= '0' && *p <= '9')
      {
        value = value * 10 + (*p - '0');
        if (++digits > 3 || value > 255)
          return false;
        ++p;
      }
      if (digits > 1 && p[-digits] == '0')
        return false; // no leading zeros
      if (part < 3)
      {
        if (*p != '.')
          return false;
        ++p;
      }
    }
    return *p == '\0';
  }

  bool validateConfig(const Config &cfg, ConfigError &err)
  {
    if (!inRange(strlen(cfg.name), 1, kMaxNameLen))
      return fail(err, "name", "must be 1-%u bytes", unsigned(kMaxNameLen));
    if (!inRange(strlen(cfg.ssid), 1, kMaxSsidLen))
      return fail(err, "wifi.ssid", "required, 1-%u bytes", unsigned(kMaxSsidLen));
    const size_t passLen = strlen(cfg.pass);
    if (passLen != 0 && !inRange(passLen, kMinPassLen, kMaxPassLen))
    {
      return fail(err, "wifi.pass", "must be empty (open network) or %u-%u bytes",
                  unsigned(kMinPassLen), unsigned(kMaxPassLen));
    }

    const bool anyNet = cfg.ip[0] || cfg.gw[0] || cfg.mask[0] || cfg.dns[0];
    if (anyNet)
    {
      if (!ipv4Valid(cfg.ip))
        return fail(err, "net.ip", "must be a valid IPv4 address");
      if (!ipv4Valid(cfg.gw))
        return fail(err, "net.gw", "must be a valid IPv4 address");
      if (!ipv4Valid(cfg.mask))
        return fail(err, "net.mask", "must be a valid IPv4 address");
      if (cfg.dns[0] && !ipv4Valid(cfg.dns))
        return fail(err, "net.dns", "must be empty or a valid IPv4 address");
    }

    if (!updateUrlValid(cfg.url))
      return fail(err, "url", "required, must start with http://, no spaces or non-ASCII (max %u bytes)",
                  unsigned(kMaxUrlLen));
    if (cfg.pendingUrl[0] && !updateUrlValid(cfg.pendingUrl))
      return fail(err, "pendingUrl", "invalid URL");
    if (!inRange(strlen(cfg.token), 1, kMaxTokenLen))
      return fail(err, "token", "required, 1-%u bytes", unsigned(kMaxTokenLen));
    if (!visibleAscii(cfg.token)) // sent as an HTTP header: a line break would corrupt the request
      return fail(err, "token", "must not contain spaces, line breaks or non-ASCII characters");
    if (cfg.interval < kMinIntervalS || cfg.interval > kMaxIntervalS)
    {
      return fail(err, "interval", "must be 180-86400 seconds");
    }
    if (!lowBattValid(cfg.lowBattMv))
      return fail(err, "lowBatt_mV", "must be 2800-4200");
    if (!battScaleValid(cfg.battScaleMv))
      return fail(err, "battScale_mV", "must be 1000-15000");
    if (!maxFastValid(cfg.maxFast))
      return fail(err, "maxFast", "must be 1-50");
    return true;
  }

  bool applyConfigJson(JsonObjectConst in, Config &cfg, ConfigError &err, bool includeInternal)
  {
    if (in.isNull())
      return fail(err, "cfg", "must be an object");
    Config next = cfg;

    if (!copyString(in["name"], next.name, sizeof next.name, "name", err))
      return false;

    JsonVariantConst wifi = in["wifi"];
    if (!wifi.isNull())
    {
      if (!wifi.is<JsonObjectConst>())
        return fail(err, "wifi", "must be an object");
      if (!copyString(wifi["ssid"], next.ssid, sizeof next.ssid, "wifi.ssid", err))
        return false;
      if (includeInternal)
      {
        if (!copyString(wifi["pass"], next.pass, sizeof next.pass, "wifi.pass", err))
          return false;
      }
      else
      {
        if (!copySecret(wifi["pass"], next.pass, sizeof next.pass, "wifi.pass", err))
          return false;
      }
    }

    JsonVariantConst net = in["net"];
    if (!net.isNull())
    {
      if (!net.is<JsonObjectConst>())
        return fail(err, "net", "must be an object");
      if (!copyString(net["ip"], next.ip, sizeof next.ip, "net.ip", err))
        return false;
      if (!copyString(net["gw"], next.gw, sizeof next.gw, "net.gw", err))
        return false;
      if (!copyString(net["mask"], next.mask, sizeof next.mask, "net.mask", err))
        return false;
      if (!copyString(net["dns"], next.dns, sizeof next.dns, "net.dns", err))
        return false;
    }

    if (!copyString(in["url"], next.url, sizeof next.url, "url", err))
      return false;
    if (includeInternal)
    {
      if (!copyString(in["token"], next.token, sizeof next.token, "token", err))
        return false;
      if (!copyString(in["pendingUrl"], next.pendingUrl, sizeof next.pendingUrl, "pendingUrl", err))
        return false;
    }
    else
    {
      if (!copySecret(in["token"], next.token, sizeof next.token, "token", err))
        return false;
    }

    uint32_t interval = next.interval;
    uint32_t lowBatt = next.lowBattMv;
    uint32_t battScale = next.battScaleMv;
    uint32_t maxFast = next.maxFast;
    if (!copyUInt(in["interval"], interval, "interval", err))
      return false;
    if (!copyUInt(in["lowBatt_mV"], lowBatt, "lowBatt_mV", err))
      return false;
    if (!copyUInt(in["battScale_mV"], battScale, "battScale_mV", err))
      return false;
    if (!copyUInt(in["maxFast"], maxFast, "maxFast", err))
      return false;
    if (lowBatt > 0xFFFF)
      return fail(err, "lowBatt_mV", "must be 2800-4200");
    if (battScale > 0xFFFF)
      return fail(err, "battScale_mV", "must be 1000-15000");
    if (maxFast > 0xFF)
      return fail(err, "maxFast", "must be 1-50");
    next.interval = interval;
    next.lowBattMv = uint16_t(lowBatt);
    next.battScaleMv = uint16_t(battScale);
    next.maxFast = uint8_t(maxFast);

    if (!validateConfig(next, err))
      return false;
    cfg = next;
    return true;
  }

  void configToJson(const Config &cfg, JsonObject out, bool forStorage)
  {
    auto secret = [&](const char *value) -> const char *
    {
      if (forStorage)
        return value;
      return value[0] ? kMasked : "";
    };
    // ArduinoJson stores a `const char[N]` by address, as if it were a literal. Going through
    // `const char *` makes it copy, so the document stays valid after `cfg` is gone.
    auto copied = [](const char *value) { return value; };
    out["name"] = copied(cfg.name);
    JsonObject wifi = out["wifi"].to<JsonObject>();
    wifi["ssid"] = copied(cfg.ssid);
    wifi["pass"] = secret(cfg.pass);
    JsonObject net = out["net"].to<JsonObject>();
    net["ip"] = copied(cfg.ip);
    net["gw"] = copied(cfg.gw);
    net["mask"] = copied(cfg.mask);
    net["dns"] = copied(cfg.dns);
    out["url"] = copied(cfg.url);
    out["token"] = secret(cfg.token);
    out["interval"] = cfg.interval;
    out["lowBatt_mV"] = cfg.lowBattMv;
    out["battScale_mV"] = cfg.battScaleMv;
    out["maxFast"] = cfg.maxFast;
    if (forStorage)
      out["pendingUrl"] = copied(cfg.pendingUrl);
  }

  void applyDefaultName(Config &cfg, const uint8_t mac[6])
  {
    if (cfg.name[0] != '\0')
      return;
    snprintf(cfg.name, sizeof cfg.name, "wallpanel-%02x%02x", mac[4], mac[5]);
  }

} // namespace walli
