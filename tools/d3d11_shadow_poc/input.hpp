#pragma once

#include <cerrno>
#include <cctype>
#include <cmath>
#include <cstdio>
#include <cstdint>
#include <cstdlib>
#include <istream>
#include <limits>
#include <stdexcept>
#include <string>
#include <vector>

namespace shadow {
struct Float4 { float x, y, z, w; };
struct UInt4 { std::uint32_t x, y, z, w; };
struct Input {
    std::uint32_t nx, ny;
    float plane, ox, oy, spacing;
    std::vector<Float4> vertices, samples;
    std::vector<UInt4> triangles;
};

inline std::string token(std::istream& in) {
    std::string s;
    in >> std::ws;
    while (in && in.peek() != EOF && !std::isspace(static_cast<unsigned char>(in.peek()))) {
        if (s.size() == 64) throw std::runtime_error("input token too long");
        s.push_back(static_cast<char>(in.get()));
    }
    if (s.empty()) throw std::runtime_error("unexpected end of input");
    return s;
}

inline std::uint32_t integer(std::istream& in, std::uint32_t max) {
    const auto s = token(in);
    std::uint64_t n = 0;
    for (char c : s) {
        if (c < '0' || c > '9') throw std::runtime_error("invalid integer");
        const auto digit = static_cast<unsigned>(c - '0');
        if (n > (std::numeric_limits<std::uint64_t>::max() - digit) / 10)
            throw std::runtime_error("integer out of range");
        n = n * 10 + digit;
        if (n > max) throw std::runtime_error("integer out of range");
    }
    return static_cast<std::uint32_t>(n);
}

inline float number(std::istream& in, double max_abs = 1000000.0) {
    const auto s = token(in);
    std::size_t i = 0;
    if (s[i] == '+' || s[i] == '-') ++i;
    bool digits = false;
    while (i < s.size() && s[i] >= '0' && s[i] <= '9') { digits = true; ++i; }
    if (i < s.size() && s[i] == '.') {
        ++i;
        while (i < s.size() && s[i] >= '0' && s[i] <= '9') { digits = true; ++i; }
    }
    if (!digits) throw std::runtime_error("invalid decimal number");
    if (i < s.size() && (s[i] == 'e' || s[i] == 'E')) {
        ++i;
        if (i < s.size() && (s[i] == '+' || s[i] == '-')) ++i;
        const auto start = i;
        while (i < s.size() && s[i] >= '0' && s[i] <= '9') ++i;
        if (i == start) throw std::runtime_error("invalid decimal exponent");
    }
    if (i != s.size()) throw std::runtime_error("invalid decimal number");
    char* end = nullptr;
    errno = 0;
    const double n = std::strtod(s.c_str(), &end);
    if (errno == ERANGE || end != s.c_str() + s.size() || !std::isfinite(n) ||
        std::abs(n) > max_abs)
        throw std::runtime_error("invalid or out-of-range number");
    const float result = static_cast<float>(n);
    if (!std::isfinite(result)) throw std::runtime_error("number not representable");
    return result;
}

inline Input read(std::istream& in) {
    const auto nv = integer(in, 200000), nt = integer(in, 200000);
    const auto ns = integer(in, 256);
    Input v{};
    v.nx = integer(in, 262144);
    v.ny = integer(in, 262144);
    const std::uint64_t points = std::uint64_t(v.nx) * v.ny;
    if (!nv || !nt || ns < 2 || !v.nx || !v.ny || points > 262144 ||
        points * ns > 16000000 || std::uint64_t(nt) * ns > 8192 ||
        points * nt * ns > 50000000)
        throw std::runtime_error("input dimensions exceed limits or are empty");
    v.plane = number(in); v.ox = number(in); v.oy = number(in); v.spacing = number(in);
    if (v.spacing <= 0 ||
        std::abs(double(v.ox) + double(v.nx - 1) * v.spacing) > 1000000 ||
        std::abs(double(v.oy) + double(v.ny - 1) * v.spacing) > 1000000)
        throw std::runtime_error("invalid spacing or grid extent");
    v.vertices.reserve(nv);
    v.triangles.reserve(nt);
    v.samples.reserve(ns);
    for (std::uint32_t i = 0; i < nv; ++i) {
        Float4 p{};
        p.x = number(in); p.y = number(in); p.z = number(in);
        v.vertices.push_back(p);
    }
    for (std::uint32_t i = 0; i < nt; ++i) {
        UInt4 t{};
        t.x = integer(in, nv - 1); t.y = integer(in, nv - 1); t.z = integer(in, nv - 1);
        v.triangles.push_back(t);
    }
    for (std::uint32_t i = 0; i < ns; ++i) {
        Float4 s{};
        s.x = number(in); s.y = number(in, 1); s.z = number(in, 1); s.w = number(in, 1);
        if (s.w < 0.0001f || (i && s.x <= v.samples.back().x))
            throw std::runtime_error("sun z must be >= 0.0001 and minutes strictly increasing in float");
        v.samples.push_back(s);
    }
    in >> std::ws;
    if (in.peek() != EOF) throw std::runtime_error("unexpected trailing input");
    if (in.bad()) throw std::runtime_error("input read failure");
    return v;
}
}
