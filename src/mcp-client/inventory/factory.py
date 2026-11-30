from typing import Any, Dict

from .provider import IInventoryProvider
from .gns3_provider import Gns3InventoryProvider
from .restconf_provider import RestconfInventoryProvider
from .empty_provider import EmptyInventoryProvider


def create_inventory_provider(platform: str, config: Dict[str, Any]) -> IInventoryProvider:
    if platform == "gns3":
        return Gns3InventoryProvider()

    if platform == "cisco-restconf":
        seeds = (config.get("inventory", {}) or {}).get("restconf", {}).get("seeds", [])
        return RestconfInventoryProvider(seed_devices=seeds)

    return EmptyInventoryProvider(platform=platform)

    