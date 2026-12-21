"""Saved multi-step desktop routines (~/.saathi/routines.json)."""

from __future__ import annotations

import json
import re
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any


class RoutineError(ValueError):
    """Invalid routine name, task, or storage error."""


_SLUG = re.compile(r"[^a-z0-9]+")


def slugify(name: str) -> str:
    s = _SLUG.sub("-", (name or "").strip().lower()).strip("-")
    return s[:48] or "routine"


@dataclass
class Routine:
    id: str
    name: str
    prompt: str
    preset: str = "balanced"
    mode: str = "background"
    description: str = ""

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


class RoutineStore:
    def __init__(self, path: Path):
        self.path = path

    @classmethod
    def in_data_dir(cls, data_dir: str | Path) -> RoutineStore:
        return cls(Path(data_dir).expanduser() / "routines.json")

    def list(self) -> list[Routine]:
        if not self.path.is_file():
            return []
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as exc:
            raise RoutineError(f"cannot read routines at {self.path}: {exc}") from exc
        if not isinstance(raw, list):
            return []
        out: list[Routine] = []
        for item in raw:
            if isinstance(item, dict) and item.get("name") and item.get("prompt"):
                out.append(
                    Routine(
                        id=str(item.get("id") or slugify(item["name"])),
                        name=str(item["name"])[:80],
                        prompt=str(item["prompt"])[:2000],
                        preset=str(item.get("preset") or "balanced"),
                        mode=str(item.get("mode") or "background"),
                        description=str(item.get("description") or "")[:200],
                    )
                )
        return out

    def _save(self, items: list[Routine]) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        tmp = self.path.with_suffix(".tmp")
        tmp.write_text(json.dumps([r.to_dict() for r in items], indent=2), encoding="utf-8")
        tmp.replace(self.path)

    def add(
        self,
        name: str,
        prompt: str,
        *,
        preset: str = "balanced",
        mode: str = "background",
        description: str = "",
    ) -> Routine:
        clean_name = (name or "").strip()
        clean_prompt = (prompt or "").strip()
        if not clean_name:
            raise RoutineError("routine name cannot be empty")
        if not clean_prompt:
            raise RoutineError("routine prompt cannot be empty")
        if preset not in ("turbo", "balanced", "precision"):
            raise RoutineError("preset must be turbo, balanced, or precision")
        if mode not in ("dry-run", "background", "drive", "guide"):
            raise RoutineError("mode must be dry-run, background, drive, or guide")
        rid = slugify(clean_name)
        items = [r for r in self.list() if r.id != rid]
        routine = Routine(
            id=rid,
            name=clean_name[:80],
            prompt=clean_prompt[:2000],
            preset=preset,
            mode=mode,
            description=(description or "").strip()[:200],
        )
        items.append(routine)
        self._save(items)
        return routine

    def get(self, name_or_id: str) -> Routine | None:
        key = (name_or_id or "").strip().lower()
        slug = slugify(key)
        for r in self.list():
            if r.id == key or r.id == slug or r.name.lower() == key:
                return r
        return None

    def remove(self, name_or_id: str) -> bool:
        key = (name_or_id or "").strip().lower()
        slug = slugify(key)
        items = self.list()
        kept = [r for r in items if r.id != key and r.id != slug and r.name.lower() != key]
        if len(kept) == len(items):
            return False
        self._save(kept)
        return True
