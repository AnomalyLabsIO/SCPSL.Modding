#pragma once

#include <cstdint>
#include <filesystem>
#include <fstream>
#include <optional>
#include <string>

// The shipped metadata can advertise v23 even when the actual layout is newer.
// Only select a parser. The generator works on a private copy of this file.
inline std::optional<int> DetectParserVersion(const std::wstring& metadataPath)
{
    using Word = std::uint32_t;
    std::ifstream file(std::filesystem::path(metadataPath), std::ios::binary | std::ios::ate);
    const std::streamoff length = file.tellg();
    Word h[2 + 31 * 3];
    if (length < std::streamoff(sizeof(h)) || !file.seekg(0).read(reinterpret_cast<char*>(h), sizeof(h)) || h[0] != 0xFAB11BAF)
        return {};

    // v29/31 use (offset, bytes), v39 adds a count to each of the 31 sections.
    const int stride = h[2] == 256 ? 2 : h[2] == 380 ? 3 : 0;
    if (!stride)
        return {};
    const auto section = [&](int i) { return h + 2 + stride * i; };
    std::int64_t end = h[2];
    for (int i = 0; i < 31; ++i)
    {
        const auto s = section(i);
        if (s[0] < end || (end = std::int64_t(s[0]) + s[1]) > length)
            return {};
    }

    // Return parameter tokens add four bytes per method in v31. Both row
    // widths can divide the same table size, so also sample MethodDef tokens.
    const auto methods = section(5);
    const auto matches = [&](Word width)
    {
        if (methods[1] % width || methods[1] / width < 8)
            return false;
        unsigned char sample[8 * 36];
        if (!file.seekg(methods[0]).read(reinterpret_cast<char*>(sample), 8 * width))
            return false;
        for (Word i = 1; i <= 8; ++i)
            if (sample[i * width - 9] != 0x06)
                return false;
        return true;
    };

    const auto wordAt = [&](std::streamoff offset, Word expected)
    {
        Word value;
        return file.seekg(offset).read(reinterpret_cast<char*>(&value), sizeof(value)) && value == expected;
    };
    int version;
    if (stride == 2)
    {
        const bool v29 = matches(32), v31 = matches(36);
        if (v29 == v31 || section(0)[1] % 8)
            return {};
        // Older layouts also have 32-byte methods, but lack the v29 attribute data range sentinel.
        const auto ranges = section(25);
        if (v29 && (!ranges[1] || ranges[1] % 8 || !wordAt(std::streamoff(ranges[0]) + ranges[1] - 8, 0x20000000)))
            return {};
        version = v31 ? 31 : 29;
    }
    else
    {
        // v39 packs indices according to their target table sizes.
        const auto indexSize = [](Word count) { return count <= 255 ? 1u : count <= 65535 ? 2u : 4u; };
        const auto pairs = section(18);
        if (!pairs[2] || pairs[1] % pairs[2])
            return {};
        const Word type = pairs[1] / pairs[2] - 4;
        if (type != 1 && type != 2 && type != 4)
            return {};
        const Word width = 20 + type + indexSize(section(19)[2]) + indexSize(section(10)[2]) + indexSize(section(14)[2]);
        const auto literals = section(0);
        if (literals[1] != 4ULL * literals[2] || literals[2] != 1ULL + section(1)[2] ||
            !wordAt(literals[0], 0) || !wordAt(std::streamoff(literals[0]) + literals[1] - 4, section(1)[1]) ||
            methods[1] != std::uint64_t(width) * methods[2] || !matches(width))
            return {};
        version = 39;
    }
    if (h[1] != 23 && h[1] != static_cast<Word>(version))
        return {};
    return version;
}
