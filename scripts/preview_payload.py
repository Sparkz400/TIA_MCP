"""How change_prepare echoes a payload in its preview: source/XML text that the worker persisted as the prepared
input file is shown by UTF-8 byte count and SHA-256 only (Classic screen edits keep their full text). A source_upsert
batch persists each item's source, so its items are shown the same way (OpennessSession.PreviewPayload)."""
from __future__ import annotations

import hashlib


def _hash_persisted_text(shown: dict) -> dict:
    for name in ("xml", "source"):
        if isinstance(shown.get(name), str):
            data = shown[name].encode("utf-8")
            shown[name] = {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}
    return shown


def preview_payload(payload: dict, kind: str | None = None) -> dict:
    shown = _hash_persisted_text(dict(payload))
    if kind == "source_upsert" and isinstance(shown.get("items"), list):
        shown["items"] = [_hash_persisted_text(dict(item)) if isinstance(item, dict) else item for item in shown["items"]]
    return shown
