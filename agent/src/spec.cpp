#include "spec.hpp"
#include <regex>
#include <sstream>
#include <stdexcept>

namespace mh {

void validate(const VmSpec& spec) {
    static const std::regex allowedName("[A-Za-z0-9][A-Za-z0-9._-]{0,62}");
    if (!std::regex_match(spec.name, allowedName))
        throw std::invalid_argument(
            "name must be 1-63 letters, digits, '.', '_' or '-', starting with a letter or digit");
    if (spec.vcpus < 1 || spec.vcpus > 64)
        throw std::invalid_argument("vCPUs must be between 1 and 64");
    if (spec.memoryMiB < 128 || spec.memoryMiB > 1048576)
        throw std::invalid_argument("memory must be between 128 and 1048576 MiB");
    if (spec.diskGiB < 1 || spec.diskGiB > 2048)
        throw std::invalid_argument("disk must be between 1 and 2048 GiB");
    if (!spec.isoPath.empty() && spec.isoPath.front() != '/')
        throw std::invalid_argument("ISO path must be absolute");
}

std::string xmlEscape(const std::string& text) {
    std::string out;
    for (const char c : text) {
        switch (c) {
            case '&':  out += "&amp;";  break;
            case '<':  out += "&lt;";   break;
            case '>':  out += "&gt;";   break;
            case '\'': out += "&apos;"; break;
            case '"':  out += "&quot;"; break;
            default:   out += c;
        }
    }
    return out;
}

// Without this, QEMU offers a very old CPU that many current systems cannot run on.
static std::string cpuXml(const std::string& type) {
    if (type == "kvm") return "<cpu mode='host-passthrough'/>";  // same as the host's CPU
    if (type == "qemu") return "<cpu mode='maximum'/>";          // everything emulation can do
    return "";
}

std::string domainXml(const VmSpec& spec, const std::string& type, const std::string& diskPath) {
    std::ostringstream xml;
    xml << "<domain type='" << type << "'>"
        << "<name>" << xmlEscape(spec.name) << "</name>"
        << "<memory unit='MiB'>" << spec.memoryMiB << "</memory>"
        << "<vcpu>" << spec.vcpus << "</vcpu>"
        << "<os><type arch='x86_64'>hvm</type><boot dev='hd'/><boot dev='cdrom'/></os>"
        << "<features><acpi/></features>"  // needed for a graceful shutdown
        << cpuXml(type)
        << "<devices>"
        << "<disk type='file' device='disk'><driver name='qemu' type='qcow2'/>"
        << "<source file='" << xmlEscape(diskPath) << "'/>"
        << "<target dev='vda' bus='virtio'/></disk>";
    if (!spec.isoPath.empty())
        xml << "<disk type='file' device='cdrom'><driver name='qemu' type='raw'/>"
            << "<source file='" << xmlEscape(spec.isoPath) << "'/>"
            << "<target dev='sda' bus='sata'/><readonly/></disk>";
    if (spec.network)
        xml << "<interface type='network'><source network='default'/>"
            << "<model type='virtio'/></interface>";
    xml << "<serial type='pty'/><console type='pty'/>"
        << "<graphics type='vnc' listen='127.0.0.1' autoport='yes'/>"  // local only
        << "<video><model type='vga'/></video>"
        << "</devices></domain>";
    return xml.str();
}

std::string volumeXml(const std::string& volumeName, unsigned long diskGiB) {
    std::ostringstream xml;
    xml << "<volume><name>" << xmlEscape(volumeName) << "</name>"
        << "<capacity unit='GiB'>" << diskGiB << "</capacity>"
        << "<allocation>0</allocation>"
        << "<target><format type='qcow2'/></target></volume>";
    return xml.str();
}

}  // namespace mh
