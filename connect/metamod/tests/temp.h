#pragma once

#include "core/util.h"

#include <cstdio>
#include <string>

namespace flute::test {

// A fresh file path under build-tests/tmp (the tests run from metamod/).
inline std::string TempPath(const std::string& name) {
    MakeDirs("build-tests/tmp");
    const std::string path = "build-tests/tmp/" + name;
    std::remove(path.c_str());
    std::remove((path + ".corrupt").c_str());
    return path;
}

}  // namespace flute::test
