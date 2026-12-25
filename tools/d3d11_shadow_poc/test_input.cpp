#include "input.hpp"
#include <iostream>
#include <sstream>

namespace {
const char* valid =
    "3 1 2 2 2\n0 0 0 1\n"
    "0 0 1\n2 0 1\n0 2 1\n0 1 2\n"
    "0 0 0 1\n60 1 0 1\n";

bool rejects(const std::string& text) {
    try { std::istringstream in(text); shadow::read(in); return false; }
    catch (const std::runtime_error&) { return true; }
}
}

int main() {
    std::istringstream in(valid);
    auto v = shadow::read(in);
    if (v.nx != 2 || v.ny != 2 || v.vertices.size() != 3 ||
        v.triangles[0].z != 2 || v.samples[1].x != 60)
        return 1;
    if (!rejects(std::string(valid) + "trailing") ||
        !rejects(std::string(65, '1')) ||
        !rejects(std::string(64, '9')) ||
        !rejects("184467440737095516160 1 2 1 1") ||
        !rejects("3 1 2 262144 2") ||
        !rejects("3 1 2 1 1 0 0 0 1 0 0 1 2 0 1 0 2 1 0 1 3 0 0 0 1 60 0 0 1") ||
        !rejects("3 1 2 1 1 0 0 0 1 0 0 1 2 0 1 0 2 1 0 1 2 999999 0 0 1 999999.001 0 0 1") ||
        !rejects("3 1 2 1 1 0 0 0 1 0 0 1 2 0 1 0 2 1 0 1 2 0 0 0 0 60 0 0 1") ||
        !rejects("3 1 2 1 1 nan 0 0 1") ||
        !rejects("3 1 2 1 1 0x1p0 0 0 1") ||
        !rejects("3 1 2 1 1 1e+ 0 0 1") ||
        !rejects("3 1 2 1 1 0 0 0 -1"))
        return 1;
    std::cout << "input tests passed\n";
}
