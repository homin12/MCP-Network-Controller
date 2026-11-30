import os
from pathlib import Path
from typing import Dict, List, Any, Optional
from loguru import logger
import yaml


class DocumentLoader:
    """
    Загружает документы из YAML-файлов в директории rag/data/.
    """

    KNOWN_DIRS = [
        "devices",
        "commands",
        "procedures",
        "best-practices",
        "gotchas",
    ]

    def __init__(self, data_dir: str = "./rag/data"):
        self.data_dir = Path(data_dir)

    def load_all_documents(self, project_id: Optional[str] = None) -> List[Dict[str, Any]]:
        documents: List[Dict[str, Any]] = []

        for subdir in self.KNOWN_DIRS:
            documents.extend(self._load_from_dir(self.data_dir / subdir))

        seen_ids = set()
        unique_docs = []
        for doc in documents:
            if doc["id"] in seen_ids:
                logger.warning(f"Duplicate document id: {doc['id']}, skipped")
                continue
            seen_ids.add(doc["id"])
            unique_docs.append(doc)

        logger.info(
            f"DocumentLoader: {len(unique_docs)} documents loaded"
            f"from {self.data_dir}"
        )
        return unique_docs

    def _load_from_dir(self, dir_path: Path) -> List[Dict[str, Any]]:
        result: List[Dict[str, Any]] = []
        if not dir_path.exists():
            logger.debug(f"Directory not found: {dir_path}")
            return result

        for yaml_path in sorted(dir_path.glob("*.yaml")):
            try:
                with open(yaml_path, "r", encoding="utf-8") as f:
                    data = yaml.safe_load(f)

                if not data or "documents" not in data:
                    logger.warning(f"No 'documents' in {yaml_path}")
                    continue

                default_platform = data.get("platform", "any")
                for doc in data["documents"]:
                    if "id" not in doc or "content" not in doc:
                        logger.warning(
                            f"Invalid document in {yaml_path}: missing id/content"
                        )
                        continue

                    metadata = doc.get("metadata", {}) or {}
                    metadata.setdefault("platform", default_platform)
                    metadata.setdefault("source_file", yaml_path.name)
                    metadata.setdefault("category", data.get("category", "unknown"))

                    result.append({
                        "id": doc["id"],
                        "content": doc["content"].strip(),
                        "metadata": metadata,
                    })

            except yaml.YAMLError as e:
                logger.error(f"YAML parse error in {yaml_path}: {e}")
            except Exception as e:
                logger.error(f"Failed to load {yaml_path}: {e}")

        return result