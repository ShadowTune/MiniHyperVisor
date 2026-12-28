#pragma once
#include <string>

namespace mh {

// What the user asks for when creating a VM.
struct VmSpec {
    std::string name;
    unsigned vcpus = 1;
    unsigned long memoryMiB = 1024;
    unsigned long diskGiB = 10;
    std::string isoPath;  // optional installer image
    bool network = true;  // connect to libvirt's "default" NAT network
};

// Throws std::invalid_argument if the request is not acceptable.
void validate(const VmSpec& spec);

std::string xmlEscape(const std::string& text);
std::string domainXml(const VmSpec& spec, const std::string& type, const std::string& diskPath);
std::string volumeXml(const std::string& volumeName, unsigned long diskGiB);

}  // namespace mh
