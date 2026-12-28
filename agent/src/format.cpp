#include "format.hpp"
#include <cstdio>
#include <iomanip>
#include <sstream>

namespace mh {

std::string jsonEscape(const std::string& text) {
    std::string out;
    for (const unsigned char c : text) {
        if (c == '"' || c == '\\') {
            out += '\\';
            out += static_cast<char>(c);
        } else if (c < 32) {
            char code[7];
            std::snprintf(code, sizeof code, "\\u%04x", c);
            out += code;
        } else {
            out += static_cast<char>(c);  // UTF-8 bytes pass through unchanged
        }
    }
    return out;
}

std::string toJson(const Host& host, const std::vector<VirtualMachine>& machines) {
    std::ostringstream out;
    out << "{\"host\":{\"cpus\":" << host.cpus << ",\"memoryMiB\":" << host.memoryMiB
        << "},\"machines\":[";
    const char* separator = "";
    for (const auto& vm : machines) {
        out << separator << "{\"name\":\"" << jsonEscape(vm.name) << "\",\"state\":\""
            << vm.state << "\",\"vcpus\":" << vm.vcpus
            << ",\"memoryMiB\":" << vm.memoryMiB << ",\"cpuTimeNs\":" << vm.cpuTimeNs
            << ",\"ip\":\"" << jsonEscape(vm.ip)
            << "\",\"uuid\":\"" << jsonEscape(vm.uuid) << "\"}";
        separator = ",";
    }
    out << "]}";
    return out.str();
}

std::string toTable(const Host& host, const std::vector<VirtualMachine>& machines) {
    std::ostringstream out;
    out << "Host: " << host.cpus << " CPUs, " << host.memoryMiB << " MiB RAM\n\n"
        << std::left << std::setw(24) << "NAME" << std::setw(16) << "STATE"
        << std::right << std::setw(6) << "vCPUs" << std::setw(12) << "RAM (MiB)"
        << "  IP" << '\n';
    for (const auto& vm : machines) {
        out << std::left << std::setw(24) << vm.name << std::setw(16) << vm.state
            << std::right << std::setw(6) << vm.vcpus << std::setw(12) << vm.memoryMiB
            << "  " << (vm.ip.empty() ? "-" : vm.ip) << '\n';
    }
    if (machines.empty()) out << "(no virtual machines)\n";
    return out.str();
}

}  // namespace mh
