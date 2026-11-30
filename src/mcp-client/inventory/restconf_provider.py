import json
from typing import Any, Dict, Optional

from loguru import logger

from .provider import IInventoryProvider, InventoryResult


class RestconfInventoryProvider(IInventoryProvider):
    """
    Инвентарь для платформы cisco-restconf.
    Использует MCP-инструмент cisco-restconf_get_network_topology.
    """
    platform = "cisco-restconf"

    def __init__(self, seed_devices: Optional[list[str]] = None):
        self._seed_devices = seed_devices or []

    async def get_inventory(self, mcp_client, project_id: str) -> InventoryResult:
        try:
            raw = await mcp_client.call_tool(
                "cisco-restconf_get_network_topology",
                {"refresh": True},
            )
        except Exception as e:
            logger.error("RESTCONF topology discovery failed: {}", e)
            return InventoryResult(
                platform=self.platform,
                source="restconf_discovery",
                warning=f"Discovery error: {e}",
            )

        payload = self._extract_payload(raw)
        if payload is None:
            logger.warning(
                "RESTCONF discovery returned an unexpected format: {}",
                str(raw)[:300],
            )
            return InventoryResult(
                platform=self.platform,
                source="restconf_discovery",
                warning="Unexpected payload from cisco-restconf_get_network_topology",
            )

        devices = self._convert_devices(payload.get("devices", []))

        warning = None
        if payload.get("failed_ips"):
            warning = f"Failed IPs: {payload['failed_ips']}"
        elif payload.get("phantom_ips"):
            warning = f"Phantom IPs: {payload['phantom_ips']}"

        logger.info(
            "RESTCONF inventory: {} devices, source=discovery",
            len(devices),
        )

        return InventoryResult(
            platform=self.platform,
            devices=devices,
            source="restconf_discovery",
            warning=warning,
        )


    def _extract_payload(self, raw: Any) -> Optional[Dict[str, Any]]:
        if isinstance(raw, dict) and "devices" in raw:
            return raw

        if not isinstance(raw, dict):
            return None

        for item in raw.get("content", []) or []:
            if item.get("type") != "text":
                continue
            value = item.get("text", "")

            for _ in range(3):
                try:
                    value = json.loads(value)
                except (TypeError, json.JSONDecodeError):
                    break

                if isinstance(value, dict) and "devices" in value:
                    return value
                if isinstance(value, list):
                    return {"devices": value}
                if not isinstance(value, str):
                    break

        return None


    def _convert_devices(self, raw_devices: list[dict]) -> list[dict]:
        """
        SupervisorAgent ожидает {"nodes": [{"name", "status", "type", ...}]}.
        Преобразуем формат discovery в этот вид, сохраняя полезные для LLM поля.
        """
        result = []
        for d in raw_devices or []:
            name = d.get("name", "")
            if not name:
                continue

            neighbors = self._compact_neighbors(d.get("neighbors", []))

            result.append({
                "name": name,
                "status": d.get("health", "online"),
                "type": "router",
                "mgmt_ip": d.get("mgmt_ip", ""),
                "platform": d.get("platform") or "cisco-ios-xe",
                "version": d.get("version") or "",
                "all_addresses": d.get("all_addresses", []),
                "neighbors": neighbors,
            })

        return result

    def _compact_neighbors(self, raw_neighbors: list[dict]) -> list[dict]:
        """
        Группируем соседей по имени. Для каждого имени собираем
        management-адрес (если есть) и список линков (local <-> remote).
        """
        grouped: dict[str, dict] = {}

        for n in raw_neighbors or []:
            name = n.get("name") or ""
            if not name:
                continue

            if name not in grouped:
                grouped[name] = {
                    "name": name,
                    "mgmt_ip": "",
                    "links": [],
                }

            entry = grouped[name]

            if n.get("is_management") and n.get("mgmt_ip"):
                entry["mgmt_ip"] = n["mgmt_ip"]

            entry["links"].append({
                "local_interface": n.get("local_interface", ""),
                "remote_interface": n.get("remote_interface", ""),
                "remote_ip": n.get("mgmt_ip", ""),
            })

        return list(grouped.values())