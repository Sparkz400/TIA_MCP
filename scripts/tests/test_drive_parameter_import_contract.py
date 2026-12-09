"""contracts/drive-parameter-import.v1.schema.json against the golden previews of fixtures/drive-parameter-import/expected (written by
tests/TiaMcp.DriveProfiles.Tests from the synthetic export files), and its hand-off against the drive_parameter_set payload schema."""
import copy
import json
import pathlib
import unittest

from jsonschema import Draft202012Validator

ROOT = pathlib.Path(__file__).resolve().parents[2]
SCHEMA = json.loads((ROOT / "contracts/drive-parameter-import.v1.schema.json").read_text(encoding="utf-8"))
PAYLOADS = json.loads((ROOT / "contracts/change-payloads.v1.schema.json").read_text(encoding="utf-8"))
EXPECTED = sorted((ROOT / "fixtures/drive-parameter-import/expected").glob("*.json"))


def validator(definition):
    # The root anyOf (preview or batch preview) would apply beside the selected definition; validate the definition alone.
    return Draft202012Validator({**{k: v for k, v in SCHEMA.items() if k != "anyOf"}, "$ref": "#/$defs/" + definition})


def load(name):
    return json.loads((ROOT / "fixtures/drive-parameter-import/expected" / name).read_text(encoding="utf-8"))


class DriveParameterImportContract(unittest.TestCase):
    def test_schema_is_valid(self):
        Draft202012Validator.check_schema(SCHEMA)

    def test_every_golden_preview_validates(self):
        self.assertGreaterEqual(len(EXPECTED), 17)
        for path in EXPECTED:
            preview = json.loads(path.read_text(encoding="utf-8"))
            with self.subTest(path.name):
                validator("batchPreview" if preview.get("mode") == "batch" else "preview").validate(preview)
                Draft202012Validator(SCHEMA).validate(preview)

    def test_every_data_row_is_imported_or_skipped(self):
        for path in EXPECTED:
            preview = json.loads(path.read_text(encoding="utf-8"))
            for summary in [t["summary"] for t in preview["targets"]] if preview.get("mode") == "batch" else [preview["summary"]]:
                with self.subTest(path.name):
                    self.assertEqual(summary["dataRows"], summary["importedRows"] + summary["skippedRows"])
                    self.assertEqual(summary["skippedRows"], sum(summary["skipCategories"].values()))

    def test_flags_cannot_claim_a_write_or_validation(self):
        preview = load("compare-drives-two-axes.Axis_A.json")
        for flag in ("nativeWrite", "valuesValidated"):
            changed = copy.deepcopy(preview)
            changed[flag] = True
            self.assertFalse(validator("preview").is_valid(changed), flag)
        changed = copy.deepcopy(preview)
        changed["rows"][0]["name"] = "r2"
        self.assertFalse(validator("preview").is_valid(changed), "an r parameter is never an imported row")
        changed = copy.deepcopy(preview)
        changed["skipped"][0]["category"] = "ignored"
        self.assertFalse(validator("preview").is_valid(changed), "skip categories are closed")

    def test_complete_handoff_is_a_drive_parameter_set_payload(self):
        handoff = load("compare-drives-two-axes.Axis_A.target.json")["handoff"]
        self.assertTrue(handoff["complete"])
        validator("handoff").validate(handoff)
        payloads = Draft202012Validator({**PAYLOADS, "$ref": "#/$defs/drive_parameter_set"})
        payloads.validate(handoff["changePrepare"]["payload"])
        incomplete = copy.deepcopy(handoff)
        incomplete["changePrepare"]["payload"]["parameters"][0]["expected"] = None
        self.assertFalse(validator("handoff").is_valid(incomplete), "a complete hand-off carries every expected value")

    def test_skeleton_is_not_complete(self):
        preview = load("compare-drives-two-axes.Axis_A.skeleton.json")
        handoff = preview["handoff"]
        self.assertFalse(handoff["complete"])
        self.assertIsNone(preview["target"])
        self.assertFalse(preview["targetChecked"])
        self.assertTrue(all(row["expected"] is None for row in handoff["changePrepare"]["payload"]["parameters"]))
        claimed = copy.deepcopy(handoff)
        claimed["complete"] = True
        self.assertFalse(validator("handoff").is_valid(claimed), "a skeleton cannot be marked complete")

    def test_batch_handoff_is_a_batched_drive_parameter_set_payload(self):
        preview = load("compare-drives-two-axes.batch.json")
        handoff = preview["handoff"]
        self.assertTrue(handoff["complete"])
        validator("batchHandoff").validate(handoff)
        payload = handoff["changePrepare"]["payload"]
        Draft202012Validator({**PAYLOADS, "$ref": "#/$defs/drive_parameter_set"}).validate(payload)
        self.assertEqual([item["hardwarePath"] for item in payload["items"]],
                         [preview["targets"][i]["driveObject"]["hardwarePath"] for i in handoff["itemTargets"]])
        self.assertEqual(len({(i["hardwarePath"], i.get("driveObjectNumber"), i.get("driveObjectIndex")) for i in payload["items"]}), len(payload["items"]))
        for flag in ("nativeWrite", "valuesValidated"):
            changed = copy.deepcopy(preview)
            changed[flag] = True
            self.assertFalse(validator("batchPreview").is_valid(changed), flag)
        skeleton = copy.deepcopy(handoff)
        skeleton["changePrepare"]["payload"]["items"][0]["parameters"][0]["expected"] = None
        self.assertFalse(validator("batchHandoff").is_valid(skeleton), "a batch item carries every expected value")
        unmarked = copy.deepcopy(handoff)
        unmarked["complete"] = False
        self.assertFalse(validator("batchHandoff").is_valid(unmarked), "an incomplete batch hand-off has no change_prepare arguments")

    def test_v21_csv_previews_report_their_language_and_import_value_only(self):
        for name, locale in (("v21-user-defined-list.en.json", "en"), ("v21-user-defined-list.de.json", "de"),
                             ("v21-parameter-view.en.json", "en"), ("v21-parameter-view-compare.en.json", "en"), ("v21-parameter-view-compare.de.json", "de")):
            preview = load(name)
            with self.subTest(name):
                self.assertEqual(preview["metadata"]["locale"], locale)
                self.assertEqual(preview["metadata"]["orderNumber"], "6SL3210-1KE21-3AF1")
                self.assertEqual({r["sourceColumn"] for r in preview["rows"]}, {"Value"})
                values = {r["name"]: r["value"] for r in preview["rows"]}
                self.assertEqual((values["p1001[0]"], values["p1120[0]"], values["p1121[0]"]), ("123.500", "12.500", "7.750"))
        changed = load("v21-user-defined-list.de.json")
        changed["metadata"]["locale"] = "fr"
        self.assertFalse(validator("preview").is_valid(changed), "the locale is en, de or null")

    def test_request_rules(self):
        check = validator("request")
        ref = "upload:" + "a" * 32
        check.validate({"uploadRef": ref})
        for fmt in ("userDefinedListCsv", "parameterViewCsv"):
            check.validate({"uploadRef": ref, "format": fmt})
        check.validate({"uploadRef": ref, "format": "starterCsv", "sourceDriveName": "SERVO_02", "hardwarePath": "/p", "driveObjectIndex": 0, "handoff": True, "maxItems": 200})
        check.validate({"uploadRef": ref, "handoff": True, "targets": [{"sourceDriveName": "A", "hardwarePath": "/p", "driveObjectIndex": 0},
                                                                       {"referenceDriveName": "R", "hardwarePath": "/q", "driveObjectNumber": 2, "projectName": "P"}]})
        for bad in [{"uploadRef": ref, "sourceDriveName": "A", "referenceDriveName": "B"},
                    {"uploadRef": ref, "driveObjectIndex": 0},
                    {"uploadRef": ref, "hardwarePath": "/p"},
                    {"uploadRef": ref, "hardwarePath": "/p", "driveObjectIndex": 0, "driveObjectNumber": 1},
                    {"uploadRef": ref, "handoff": True, "maxItems": 201},
                    {"uploadRef": ref, "format": "xml"},
                    {"uploadRef": "upload:x"},
                    {"uploadRef": ref, "targets": []},
                    {"uploadRef": ref, "targets": [{"hardwarePath": "/p"}]},
                    {"uploadRef": ref, "targets": [{"hardwarePath": "/p", "driveObjectIndex": 0, "driveObjectNumber": 1}]},
                    {"uploadRef": ref, "targets": [{"hardwarePath": "/p", "driveObjectIndex": 0, "sourceDriveName": "A", "referenceDriveName": "B"}]},
                    {"uploadRef": ref, "targets": [{"hardwarePath": "/p", "driveObjectIndex": 0, "value": 1}]},
                    {"uploadRef": ref, "targets": [{"hardwarePath": "/p", "driveObjectIndex": 0}], "sourceDriveName": "A"},
                    {"uploadRef": ref, "targets": [{"hardwarePath": "/p", "driveObjectIndex": 0}], "offset": 5},
                    {"uploadRef": ref, "targets": [{"hardwarePath": "/p", "driveObjectIndex": 0}] * 33}]:
            with self.subTest(bad):
                self.assertFalse(check.is_valid(bad))


if __name__ == "__main__":
    unittest.main()
