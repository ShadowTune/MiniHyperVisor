#pragma once
#include "hypervisor.hpp"
#include <string>
#include <vector>

namespace mh {

std::string jsonEscape(const std::string& text);
std::string toJson(const Host& host, const std::vector<VirtualMachine>& machines);
std::string toTable(const Host& host, const std::vector<VirtualMachine>& machines);

}  // namespace mh
