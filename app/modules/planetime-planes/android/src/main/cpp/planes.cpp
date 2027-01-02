// The aircraft as one layer of the map, drawn with OpenGL.
#include <GLES3/gl3.h>
#include <android/log.h>
#include <jni.h>

#include <mln/style/layers/custom_layer_host.hpp>

#include "planes.hpp"

namespace {

using planetime::Instance;

/// One sky for the app, whatever happens to the map: a new style, or a new drawing surface.
planetime::Planes sky;

constexpr char VERTEX[] = R"(#version 300 es
precision highp float;
layout(location = 0) in vec4 place;   // x, y, across, up
layout(location = 1) in vec3 pose;    // sine, cosine, cell
layout(location = 2) in vec4 color;
uniform float cells;
out vec2 at;
out vec4 tint;
void main() {
  vec2 corner = vec2(gl_VertexID & 1, gl_VertexID >> 1) * 2.0 - 1.0;
  vec2 turned = vec2(corner.x * pose.y + corner.y * pose.x, corner.y * pose.y - corner.x * pose.x);
  gl_Position = vec4(place.xy + turned * place.zw, 0.0, 1.0);
  at = vec2(corner.x * 0.5 + 0.5, (pose.z + 0.5 - corner.y * 0.5) / cells);
  tint = color;
})";

constexpr char FRAGMENT[] = R"(#version 300 es
precision highp float;
uniform sampler2D silhouettes;
uniform vec4 halo;
uniform float haloWidth;
uniform float reach;
in vec2 at;
in vec4 tint;
out vec4 result;
void main() {
  float away = (0.5 - texture(silhouettes, at).r) * 2.0 * reach;
  float soft = max(fwidth(away), 0.0001) * 0.7;
  float body = 1.0 - smoothstep(-soft, soft, away);
  float around = (1.0 - smoothstep(-soft, soft, away - haloWidth)) * halo.a;
  result = mix(vec4(halo.rgb, 1.0) * around, vec4(tint.rgb, 1.0), body) * tint.a;
})";

GLuint compile(GLenum kind, const char *source) {
  const GLuint shader = glCreateShader(kind);
  glShaderSource(shader, 1, &source, nullptr);
  glCompileShader(shader);
  GLint fine = 0;
  glGetShaderiv(shader, GL_COMPILE_STATUS, &fine);
  if (!fine) {
    char why[512] = "";
    glGetShaderInfoLog(shader, sizeof(why), nullptr, why);
    __android_log_print(ANDROID_LOG_ERROR, "PlanetimePlanes", "shader: %s", why);
  }
  return shader;
}

class PlaneLayer final : public mln::style::CustomLayerHost {
public:
  void initialize(const mln::style::CustomLayerInitParameters &) override {
    _program = glCreateProgram();
    const GLuint vertex = compile(GL_VERTEX_SHADER, VERTEX), fragment = compile(GL_FRAGMENT_SHADER, FRAGMENT);
    glAttachShader(_program, vertex);
    glAttachShader(_program, fragment);
    glLinkProgram(_program);
    glDeleteShader(vertex);
    glDeleteShader(fragment);
    _halo = glGetUniformLocation(_program, "halo");
    _haloWidth = glGetUniformLocation(_program, "haloWidth");
    glUseProgram(_program);
    glUniform1i(glGetUniformLocation(_program, "silhouettes"), 0);
    glUniform1f(glGetUniformLocation(_program, "cells"), planetime::atlas::COUNT);
    glUniform1f(glGetUniformLocation(_program, "reach"), planetime::atlas::REACH);

    glGenTextures(1, &_texture);
    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, _texture);
    glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
    const auto pixels = planetime::silhouettes();
    glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, planetime::atlas::CELL, planetime::atlas::CELL * planetime::atlas::COUNT, 0, GL_RED, GL_UNSIGNED_BYTE, pixels.data());
    glPixelStorei(GL_UNPACK_ALIGNMENT, 4);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
    glBindTexture(GL_TEXTURE_2D, 0);

    glGenVertexArrays(1, &_shape);
    glGenBuffers(1, &_buffer);
    glBindVertexArray(_shape);
    glBindBuffer(GL_ARRAY_BUFFER, _buffer);
    const auto column = [](GLuint index, GLint size, GLenum type, GLboolean whole, size_t from) {
      glEnableVertexAttribArray(index);
      glVertexAttribPointer(index, size, type, whole, sizeof(Instance), reinterpret_cast<const void *>(from));
      glVertexAttribDivisor(index, 1);
    };
    column(0, 4, GL_FLOAT, GL_FALSE, offsetof(Instance, x));
    column(1, 3, GL_FLOAT, GL_FALSE, offsetof(Instance, sine));
    column(2, 4, GL_UNSIGNED_BYTE, GL_TRUE, offsetof(Instance, color));
    glBindVertexArray(0);
    glBindBuffer(GL_ARRAY_BUFFER, 0);
  }

  void render(const mln::style::CustomLayerRenderParameters &at) override {
    sky.frame({at.width, at.height, at.longitude, at.zoom, at.bearing, at.projectionMatrix.data()}, _instances);
    if (_instances.empty() || !_program) return;

    glUseProgram(_program);
    const auto halo = sky.halo();
    glUniform4f(_halo, halo.red, halo.green, halo.blue, halo.alpha);
    glUniform1f(_haloWidth, halo.width);
    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, _texture);
    glBindSampler(0, 0);

    glDisable(GL_DEPTH_TEST);
    glDisable(GL_STENCIL_TEST);
    glDisable(GL_CULL_FACE);
    glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
    glEnable(GL_BLEND);
    glBlendEquation(GL_FUNC_ADD);
    glBlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA);

    glBindVertexArray(_shape);
    glBindBuffer(GL_ARRAY_BUFFER, _buffer);
    // A new buffer each time, so that the chip never has to finish with the old one first.
    glBufferData(GL_ARRAY_BUFFER, static_cast<GLsizeiptr>(_instances.size() * sizeof(Instance)), _instances.data(), GL_STREAM_DRAW);
    glDrawArraysInstanced(GL_TRIANGLE_STRIP, 0, 4, static_cast<GLsizei>(_instances.size()));
    glBindVertexArray(0);
    glBindBuffer(GL_ARRAY_BUFFER, 0);
    glBindTexture(GL_TEXTURE_2D, 0);
  }

  void contextLost() override { _program = _texture = _shape = _buffer = 0; }

  void deinitialize() override {
    if (_program) glDeleteProgram(_program);
    if (_texture) glDeleteTextures(1, &_texture);
    if (_shape) glDeleteVertexArrays(1, &_shape);
    if (_buffer) glDeleteBuffers(1, &_buffer);
    contextLost();
  }

private:
  GLuint _program = 0, _texture = 0, _shape = 0, _buffer = 0;
  GLint _halo = -1, _haloWidth = -1;
  std::vector<Instance> _instances;
};

}  // namespace

extern "C" {

/// The map owns it from here on, and deletes it.
JNIEXPORT jlong JNICALL Java_expo_modules_planetimeplanes_Sky_layer(JNIEnv *, jobject) {
  return reinterpret_cast<jlong>(static_cast<mln::style::CustomLayerHost *>(new PlaneLayer()));
}

JNIEXPORT void JNICALL Java_expo_modules_planetimeplanes_Sky_set(JNIEnv *env, jobject, jobject rows, jint count, jdouble skew) {
  const auto *from = static_cast<const double *>(env->GetDirectBufferAddress(rows));
  const auto room = env->GetDirectBufferCapacity(rows) / static_cast<jlong>(planetime::Planes::COLUMNS * sizeof(double));
  if (from && count >= 0) sky.set(from, static_cast<size_t>(std::min<jlong>(count, room)), skew);
}

JNIEXPORT void JNICALL Java_expo_modules_planetimeplanes_Sky_look(JNIEnv *env, jobject, jdoubleArray sizes, jdoubleArray halo) {
  double ring[5] = {};
  env->GetDoubleArrayRegion(halo, 0, 5, ring);
  const jsize count = env->GetArrayLength(sizes);
  std::vector<double> stops(static_cast<size_t>(count));
  env->GetDoubleArrayRegion(sizes, 0, count, stops.data());
  sky.look(stops.data(), stops.size(), {static_cast<float>(ring[0]), static_cast<float>(ring[1]), static_cast<float>(ring[2]), static_cast<float>(ring[3]), static_cast<float>(ring[4])});
}

JNIEXPORT jdouble JNICALL Java_expo_modules_planetimeplanes_Sky_pause(JNIEnv *, jobject) { return sky.wait(); }

}
