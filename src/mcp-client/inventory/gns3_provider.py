import json
from loguru import logger

from .provider import IInventoryProvider, InventoryResult


class Gns3InventoryProvider(IInventoryProvider):
    platform = "gns3"

    async def get_inventory(self, mcp_client, project_id: str) -> InventoryResult:
        try:
            raw = await mcp_client.call_tool("gns3_get_inventory", {"projectId": project_id})
        except Exception as e:
            logger.error("GNS3 inventory failed: {}", e)
            return InventoryResult(
                platform=self.platform,
                source="gns3_api",
                warning=f"GNS3 API error: {e}",
            )

        if isinstance(raw, dict) and "content" in raw:
            for item in raw["content"]:
                if item.get("type") == "text":
                    try:
                        parsed = json.loads(item["text"])
                        return InventoryResult(
                            platform=self.platform,
                            devices=parsed.get("nodes", []),
                            source="gns3_api",
                        )
                    except json.JSONDecodeError:
                        pass

        if isinstance(raw, dict) and "nodes" in raw:
            return InventoryResult(
                platform=self.platform,
                devices=raw["nodes"],
                source="gns3_api",
            )

        return InventoryResult(
            platform=self.platform,
            source="gns3_api",
            warning="Unexpected inventory format from gns3_get_inventory",
        )