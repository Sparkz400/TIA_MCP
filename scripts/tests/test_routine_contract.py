"""contracts/routine.v1.schema.json against the routine fixtures the Host checks (tests/TiaMcp.Routines.Tests)."""
import copy
import json
import pathlib
import unittest

from jsonschema import Draft202012Validator, ValidationError

ROOT = pathlib.Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "fixtures" / "routines"


def load(path):
    return json.loads(path.read_text(encoding="utf-8"))


class RoutineContract(unittest.TestCase):
    def setUp(self):
        schema = load(ROOT / "contracts" / "routine.v1.schema.json")
        Draft202012Validator.check_schema(schema)
        self.validator = Draft202012Validator(schema)
        self.kinds = set(load(ROOT / "contracts" / "change-kinds.v1.json")["kinds"])

    def test_valid_routine_uses_catalog_kinds(self):
        routine = load(FIXTURES / "valid.routine.json")
        self.validator.validate(routine)
        self.assertLessEqual({step["kind"] for step in routine["steps"]}, self.kinds)

    def test_schema_refuses_command_members_and_bad_shapes(self):
        with self.assertRaises(ValidationError):
            self.validator.validate(load(FIXTURES / "invalid-command-step.routine.json"))
        valid = load(FIXTURES / "valid.routine.json")
        for change in (lambda r: r.update(schemaVersion=2), lambda r: r.update(save="always"), lambda r: r.update(steps=[]),
                       lambda r: r.update(steps=[r["steps"][0]] * 201), lambda r: r["steps"][0].update(id="bad id"),
                       lambda r: r["steps"][0].pop("payload"), lambda r: r["steps"][0].update(continueOnFailure="yes"),
                       lambda r: r.update(shell="cmd.exe"), lambda r: r["project"].update(path="C:/x.ap21")):
            routine = copy.deepcopy(valid)
            change(routine)
            with self.assertRaises(ValidationError):
                self.validator.validate(routine)

    def test_host_only_refusals_are_schema_valid(self):
        # The schema cannot know the change-kind catalog or compare ids without case; the Host refuses both (InvalidRoutine).
        unknown = load(FIXTURES / "invalid-unknown-kind.routine.json")
        self.validator.validate(unknown)
        self.assertNotIn(unknown["steps"][0]["kind"], self.kinds)
        duplicate = load(FIXTURES / "invalid-duplicate-ids.routine.json")
        self.validator.validate(duplicate)
        self.assertEqual(len({step["id"].lower() for step in duplicate["steps"]}), 1)


if __name__ == "__main__":
    unittest.main()
