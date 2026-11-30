from loguru import logger

from .provider import IInventoryProvider, InventoryResult


class EmptyInventoryProvider(IInventoryProvider):
    """
    Провайдер-заглушка для платформ, у которых ещё нет способа
    собрать инвентарь. Возвращает пустой список, чтобы агент
    не получал нерелевантный контекст от другой платформы.
    """

    def __init__(self, platform: str):
        self.platform = platform

    async def get_inventory(self, mcp_client, project_id: str) -> InventoryResult:
        logger.warning(
            "InventoryProvider: no implementation for platform '{}'. "
            "Returning an empty inventory.",
            self.platform,
        )
        return InventoryResult(
            platform=self.platform,
            source="empty",
            warning=f"No inventory provider for platform '{self.platform}'",
        )