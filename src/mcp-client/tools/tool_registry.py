from typing import Dict, List, Set
from dataclasses import dataclass


@dataclass(frozen=True)
class ToolRule:
    function: str
    platform: str
    tools: Set[str]


class ToolRegistry:
    """
    Матрица «функция X платформа -> MCP-инструменты».
    """

    def __init__(self, rules: List[ToolRule]):
        self._index: Dict[tuple[str, str], Set[str]] = {
            (r.function, r.platform): r.tools for r in rules
        }

    def resolve(self, function: str, platform: str) -> List[str]:
        return sorted(self._index.get((function, platform), set()))

    def has(self, function: str, platform: str) -> bool:
        return (function, platform) in self._index


def build_default_registry() -> ToolRegistry:
    """Матрица для текущих платформ."""

    gns3_write = {"gns3_get_device_config", "gns3_apply_config"}
    gns3_read  = {"gns3_get_device_config"}

    rc_write   = {"cisco-restconf_get_device_info", 
                  "cisco-restconf_configure_interface", 
                  "cisco-restconf_patch_config", 
                  "cisco-restconf_ping_from_device", 
                  "cisco-restconf_get_routing_table",
                  "cisco-restconf_get_interface_stats",
                  "cisco-restconf_configure_static_route",
                  "cisco-restconf_configure_ospf",
                  "cisco-restconf_manage_acl",
                  "cisco-restconf_get_acl",
                  "cli_save_configuration",
                  "cli_get_device_logs",
                  "cli_list_checkpoints",
                  "cli_create_checkpoint",
                  "cli_rollback_checkpoint"
                  "cli_traceroute_from_device",}
    rc_read    = {"cisco-restconf_get_device_info", 
                  "cisco-restconf_get_routing_table",
                  "cisco-restconf_get_interface_stats",
                  "cisco-restconf_get_acl",
                    "cli_get_device_logs",
                    "cli_list_checkpoints",}

    rc_exec    = {"cisco-restconf_get_device_info", 
                  "cisco-restconf_ping_from_device", 
                  "cisco-restconf_get_routing_table",
                  "cisco-restconf_get_interface_stats",
                  "cisco-restconf_get_acl",
                  "cli_traceroute_from_device",
                    "cli_get_device_logs",
                    "cli_list_checkpoints",}

    rc_config = {
        "cisco-restconf_get_device_info", 
                  "cisco-restconf_configure_interface", 
                  "cisco-restconf_ping_from_device", 
                  "cisco-restconf_get_routing_table",
                  "cisco-restconf_configure_static_route",
                  "cisco-restconf_configure_ospf",
                  "cli_save_configuration",
    }

    rc_security = {
        "cisco-restconf_get_device_info",
        "cisco-restconf_get_acl",
        "cli_get_device_logs",
        "cli_ping_from_device",
        "cisco-restconf_manage_acl",
        "cli_create_checkpoint",
        "cli_save_configuration",
    }

    rc_optimizer = {
        "cisco-restconf_get_routing_table",
        "cisco-restconf_get_interface_stats",
        "cisco-restconf_read_acl",         
        "cli_get_device_logs",
        "cli_ping_from_device",
        "cli_traceroute_from_device",
        "cisco-restconf_configure_static_route",
        "cisco-restconf_configure_ospf",
    }

    rc_monitoring = {
        "cisco-restconf_get_device_info",
        "cisco-restconf_get_routing_table",
        "cisco-restconf_get_interface_stats",
        "cisco-restconf_read_acl",
        "cisco-restconf_get_network_topology",
        "cli_get_device_logs",
        "cli_ping_from_device",
        "cli_traceroute_from_device",
    }

    return ToolRegistry([
        ToolRule("routing",   "gns3", gns3_write),
        ToolRule("config",    "gns3", gns3_write),
        ToolRule("execute",   "gns3", {"gns3_get_device_config", "gns3_apply_config"}),
        ToolRule("security",  "gns3", gns3_write),
        ToolRule("network_optimizer", "gns3", gns3_write),
        ToolRule("monitoring", "gns3", gns3_read),

        ToolRule("routing",   "cisco-restconf", rc_write),
        ToolRule("config",    "cisco-restconf", rc_config),
        ToolRule("execute",   "cisco-restconf", rc_exec),
        ToolRule("security",  "cisco-restconf", rc_security),
        ToolRule("network_optimizer", "cisco-restconf", rc_optimizer),
        ToolRule("monitoring", "cisco-restconf", rc_monitoring),
    ])