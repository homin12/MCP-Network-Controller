from abc import ABC, abstractmethod
from dataclasses import dataclass, field
from typing import Any, Dict, List, Optional


@dataclass
class InventoryResult:
    """Результат сбора инвентаря для конкретной платформы."""
    platform: str
    devices: List[Dict[str, Any]] = field(default_factory=list)
    source: str = ""
    warning: Optional[str] = None

    def to_legacy_dict(self) -> Dict[str, Any]:
        """
        Приводит результат к формату, ожидаемому супервайзером
        ({"nodes": [...], "node_count": N}).
        """
        return {
            "nodes": self.devices,
            "node_count": len(self.devices),
            "platform": self.platform,
            "source": self.source,
            "warning": self.warning,
        }


class IInventoryProvider(ABC):
    """Инвентарь для одной платформы."""
    platform: str

    @abstractmethod
    async def get_inventory(self, mcp_client, project_id: str) -> InventoryResult:
        ...