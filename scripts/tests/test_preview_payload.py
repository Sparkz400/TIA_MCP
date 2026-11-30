import hashlib
import unittest

from preview_payload import preview_payload


class PreviewPayloadTests(unittest.TestCase):
    def test_persisted_text_is_shown_by_length_and_hash(self):
        payload = {"language": "SCL", "source": "FUNCTION Ä : Void\nEND_FUNCTION", "expectedBlockNames": ["Ä"]}
        shown = preview_payload(payload)
        data = payload["source"].encode("utf-8")
        self.assertEqual({"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}, shown["source"])
        self.assertEqual(payload["expectedBlockNames"], shown["expectedBlockNames"])
        self.assertIsInstance(payload["source"], str)

    def test_source_batch_items_are_shown_by_length_and_hash(self):
        payload = {"scopePath": "/s", "items": [{"language": "SCL", "source": "FUNCTION A : Void\nEND_FUNCTION", "expectedBlockNames": ["A"]},
                                                {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": []}}]}
        shown = preview_payload(payload, "source_upsert")
        data = payload["items"][0]["source"].encode("utf-8")
        self.assertEqual({"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}, shown["items"][0]["source"])
        self.assertEqual(payload["items"][1], shown["items"][1])
        self.assertIsInstance(payload["items"][0]["source"], str)
        # Other batch kinds keep their items as sent.
        self.assertEqual(payload["items"], preview_payload(payload, "block_rename")["items"])

    def test_other_payloads_are_unchanged(self):
        payload = {"blockPath": "/x", "source": {"libraryId": "l"}}
        self.assertEqual(payload, preview_payload(payload))


if __name__ == "__main__":
    unittest.main()
