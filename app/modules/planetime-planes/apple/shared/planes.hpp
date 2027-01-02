// Where every aircraft is at this moment, ready to be drawn. Android (OpenGL) and iOS (Metal) share it.
//
// The apps could leave this to MapLibre's symbols, and did. But MapLibre arranges all symbols anew three times a second
// while the map moves, and then sends every one of them to the graphics chip again. With 1,500 aircraft that is a dropped
// frame each time. Here an aircraft costs a few multiplications, and all of them together are one draw call.
#pragma once

#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <mutex>
#include <vector>

#include "atlas.h"

namespace planetime {

/// What the graphics chip is told about one aircraft. Both shaders read these 32 bytes.
struct Instance {
  float x, y;           // where it is, in clip space
  float across, up;     // half its size there
  float sine, cosine;   // of its heading on the screen
  float cell;           // which silhouette
  uint8_t color[4];     // and its strength as alpha
};
static_assert(sizeof(Instance) == 32);

struct Camera {
  double width, height;  // in points
  double longitude, zoom, bearing;
  const double *matrix;  // from map pixels at this zoom to clip space, column by column
};

struct Halo {
  float red = 0, green = 0, blue = 0, alpha = 0;
  float width = 0;  // in points, around an aircraft of size 1
};

class Planes {
public:
  /// How an app hands over an aircraft, all of them in one array. `pack()` in src/map/planes.ts writes it.
  enum Column { LON, LAT, TRACK, KNOTS, AT, FIXED_AT, OFF_LON, OFF_LAT, OFF_TRACK, COLOR, STRENGTH, CELL, ORDER, COLUMNS };

  /// `skew`: the server's clock minus this one, in milliseconds.
  void set(const double *rows, size_t count, double skew) {
    std::vector<Plane> next;
    next.reserve(count);
    for (size_t i = 0; i < count; i++) next.push_back(read(rows + i * COLUMNS));
    // The higher aircraft is drawn over the lower one.
    std::stable_sort(next.begin(), next.end(), [](const Plane &a, const Plane &b) { return a.order < b.order; });
    std::lock_guard lock(_mutex);
    _planes.swap(next);
    _skew = skew;
  }

  /// `sizes`: zoom, size, zoom, size, and so on, with even steps in between.
  void look(const double *sizes, size_t count, Halo halo) {
    std::lock_guard lock(_mutex);
    _sizes.assign(sizes, sizes + count);
    _halo = halo;
  }

  Halo halo() const {
    std::lock_guard lock(_mutex);
    return _halo;
  }

  /// Everything in view, in drawing order. The vector is the caller's, so that it is filled again and not made again.
  void frame(const Camera &camera, std::vector<Instance> &out) {
    out.clear();
    std::lock_guard lock(_mutex);
    const double now = clock() + _skew;
    const double world = 512 * std::exp2(camera.zoom);
    const double center = camera.longitude / 360 + 0.5;
    const double size = sizeAt(camera.zoom);
    const double across = size * atlas::POINTS / camera.width, up = size * atlas::POINTS / camera.height;
    const double *m = camera.matrix;
    double fastest = 0, correction = 0;

    for (const Plane &plane : _planes) {
      const double age = std::max(0.0, now - plane.at);
      const double left = ease((now - plane.fixedAt) / BLEND_MS);
      const double flown = std::min(age, COAST_MS);
      const double lon = plane.lon + plane.lonPerMs * flown + plane.offLon * left;
      const double lat = plane.lat + plane.latPerMs * flown + plane.offLat * left;

      double x = lon / 360 + 0.5;
      x += std::round(center - x);  // the nearest of all the worlds side by side
      const double px = x * world, py = northing(lat) * world;
      const double w = m[3] * px + m[7] * py + m[15];
      if (w <= 0) continue;
      const double cx = (m[0] * px + m[4] * py + m[12]) / w, cy = (m[1] * px + m[5] * py + m[13]) / w;
      if (std::abs(cx) > 1 + across || std::abs(cy) > 1 + up) continue;

      if (age < COAST_MS) fastest = std::max(fastest, plane.worldsPerMs);
      if (left > 0) correction = std::max(correction, (std::abs(plane.offLon) + std::abs(plane.offLat)) * left);

      const double heading = (plane.track + plane.offTrack * left - camera.bearing) * M_PI / 180;
      const double strength = plane.strength * (1 - 0.75 * std::clamp((age - FADE_FROM_MS) / FADE_FOR_MS, 0.0, 1.0));
      out.push_back({static_cast<float>(cx), static_cast<float>(cy), static_cast<float>(across), static_cast<float>(up),
                     static_cast<float>(std::sin(heading)), static_cast<float>(std::cos(heading)), plane.cell,
                     {plane.color[0], plane.color[1], plane.color[2], static_cast<uint8_t>(std::lround(255 * strength))}});
    }

    // Half a point at a time looks like flying, and every frame is the whole map drawn again. So no more often than that.
    const double pointsPerMs = fastest * world;
    _wait = pointsPerMs > 0 ? std::clamp(0.5 / pointsPerMs, FAST_MS, SLOW_MS) : SLOW_MS;
    if (correction / 360 * world > 1) _wait = FAST_MS;
  }

  /// How long the last frame stays true enough, in milliseconds.
  double wait() const {
    std::lock_guard lock(_mutex);
    return _wait;
  }

private:
  // The same as in src/core/glide.ts, which answers for the one aircraft that is selected.
  static constexpr double BLEND_MS = 1400, COAST_MS = 45'000, FADE_FROM_MS = 40'000, FADE_FOR_MS = 50'000;
  static constexpr double FAST_MS = 33, SLOW_MS = 2000;

  struct Plane {
    double lon, lat, lonPerMs, latPerMs, worldsPerMs, track, at, fixedAt, offLon, offLat, offTrack, strength, order;
    float cell;
    std::array<uint8_t, 3> color;
  };

  static Plane read(const double *row) {
    const double narrow = std::max(0.05, std::cos(row[LAT] * M_PI / 180)), heading = row[TRACK] * M_PI / 180;
    const double degreesPerMs = row[KNOTS] / 60 / 3'600'000;
    const auto rgb = static_cast<uint32_t>(row[COLOR]);
    return {row[LON], row[LAT], degreesPerMs * std::sin(heading) / narrow, degreesPerMs * std::cos(heading),
            degreesPerMs / narrow / 360, row[TRACK], row[AT], row[FIXED_AT], row[OFF_LON], row[OFF_LAT], row[OFF_TRACK],
            row[STRENGTH], row[ORDER], static_cast<float>(row[CELL]),
            {static_cast<uint8_t>(rgb >> 16), static_cast<uint8_t>(rgb >> 8), static_cast<uint8_t>(rgb)}};
  }

  static double clock() {
    return std::chrono::duration<double, std::milli>(std::chrono::system_clock::now().time_since_epoch()).count();
  }
  static double ease(double t) { return t >= 1 ? 0 : std::pow(1 - std::max(0.0, t), 3); }
  /// How far down the map a latitude is, from 0 to 1.
  static double northing(double lat) {
    const double s = std::sin(std::clamp(lat, -85.05, 85.05) * M_PI / 180);
    return 0.5 - std::log((1 + s) / (1 - s)) / (4 * M_PI);
  }

  double sizeAt(double zoom) const {
    if (_sizes.size() < 2) return 1;
    if (zoom <= _sizes[0]) return _sizes[1];
    for (size_t i = 2; i + 1 < _sizes.size(); i += 2)
      if (zoom < _sizes[i]) {
        const double t = (zoom - _sizes[i - 2]) / (_sizes[i] - _sizes[i - 2]);
        return _sizes[i - 1] + t * (_sizes[i + 1] - _sizes[i - 1]);
      }
    return _sizes.back();
  }

  mutable std::mutex _mutex;
  std::vector<Plane> _planes;
  std::vector<double> _sizes;
  Halo _halo;
  double _skew = 0, _wait = SLOW_MS;
};

/// The silhouettes, one under the other.
inline std::vector<uint8_t> silhouettes() {
  std::vector<uint8_t> out;
  out.reserve(atlas::CELL * atlas::CELL * atlas::COUNT + 2);
  uint32_t bits = 0;
  int have = 0;
  for (const char *c = atlas::BASE64; *c && *c != '='; c++) {
    const int v = *c >= 'a' ? *c - 'a' + 26 : *c >= 'A' ? *c - 'A' : *c >= '0' ? *c - '0' + 52 : *c == '+' ? 62 : 63;
    bits = bits << 6 | static_cast<uint32_t>(v);
    if ((have += 6) >= 8) out.push_back(static_cast<uint8_t>(bits >> (have -= 8)));
  }
  out.resize(atlas::CELL * atlas::CELL * atlas::COUNT);
  return out;
}

}  // namespace planetime
