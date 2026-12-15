"""contracts/change-payloads.v1.schema.json agrees with the worker's payload parsers on payloads whose verdict the code fixes.

Each case is (kind, payload, worker accepts). The expectations follow the cited worker rules; they are not native evidence.

Every inline kind also carries `examples`: payloads with synthetic names whose shapes and literal values come from the
qualification harnesses (scripts/qualify_*.py) and the accepted cases below. They show a valid shape, not a payload that
applies to any project: paths, names, hashes and credential references stand for what inventory returns."""
import json
import pathlib
import re
import unittest

from jsonschema import Draft202012Validator

ROOT = pathlib.Path(__file__).resolve().parents[2]
DOCUMENT = json.loads((ROOT / "contracts/change-payloads.v1.schema.json").read_text(encoding="utf-8"))
HMI_DEVICE = {"projectCopyId": "a", "sessionGeneration": "b", "hmiPath": "/h", "objectPath": "/h", "family": "unified", "kind": "hmiDevice"}

CASES = [
    # Batching (ChangeBatchRules.cs): only batch kinds take items; never nested or beside a single edit.
    ("hardware_delete", {"hardwarePath": "x"}, True),
    ("hardware_delete", {"hardwarePath": "x", "items": [{}]}, False),
    ("block_rename", {"blockName": "A", "items": [{}]}, False),
    ("block_rename", {"items": [{"blockName": "A", "newName": "B", "items": None}]}, False),
    ("block_rename", {"items": [{"blockName": "A", "newName": "B"}], "scopePath": None}, True),
    ("tag_table_create", {"tagTableName": "T"}, True),
    ("tag_table_create", {"items": [{"tagTableName": "T"}]}, True),
    # Technology objects: one object, or items of one object each.
    ("to_parameters", {"name": "Axis_1", "parameters": {"Modulo.Enable": True}}, True),
    ("to_parameters", {"items": [{"name": "Axis_1", "parameters": {"Modulo.Enable": True}}, {"technologyPath": "/p/technology/Axis_2", "parameters": {"Modulo.Length": 500}}]}, True),
    ("to_parameters", {"items": [{"name": "Axis_1"}]}, False),
    ("to_parameters", {"items": [{"parameters": {"Modulo.Enable": True}}]}, False),
    ("to_parameters", {"name": "Axis_1", "parameters": {"Modulo.Enable": True}, "items": [{"name": "Axis_2", "parameters": {}}]}, False),
    ("to_parameters", {"items": [{"name": "Axis_1", "parameters": {}, "items": []}]}, False),
    # Namespaces (ObjectModel.cs): "" is the root namespace; tag tables have none.
    ("type_rename", {"typeName": "T", "newName": "U", "namespace": ""}, True),
    ("tag_delete", {"tagTableName": "T", "memberName": "a", "dependencyPolicy": "rejectReferenced"}, True),
    ("tag_delete", {"tagTableName": "T", "memberName": "a"}, False),
    ("tag_delete", {"tagTableName": "T", "memberName": "a", "dependencyPolicy": "rejectReferenced", "namespace": "N"}, False),
    # Technology objects (TechnologyEditing.cs, TechnologyConnections.cs).
    ("to_connect", {"name": "Axis_1", "role": "actor", "inputAddress": 256, "outputAddress": 256}, True),
    ("to_connect", {"name": "Axis_1", "role": "sensor", "hardwarePath": "x"}, False),
    ("to_connect", {"name": "Axis_1", "role": "sensor", "sensorIndex": 0, "hardwarePath": "x", "telegramType": "MainTelegram"}, True),
    ("to_connect", {"name": "Axis_1", "role": "actor", "hardwarePath": "x", "telegramType": "Main"}, False),
    # Connection sets (TechnologyConnectionRules.cs, #361): 1..16 rows, strict rows, encoder options on sensor/encoder slots.
    ("to_connect", {"name": "Axis_1", "role": "sensor", "sensorIndex": 1, "sensorActivation": False}, True),
    ("to_connect", {"name": "Axis_1", "role": "sensor", "sensorIndex": 1, "sensorChannel": 3}, False),
    ("to_connect", {"name": "Axis_1", "role": "actor", "hardwarePath": "x", "telegramType": "MainTelegram", "replaceConnected": True}, True),
    ("to_connect", {"connections": [{"technologyPath": "/p/technology/A", "role": "actor", "tagName": "T"}, {"name": "B", "role": "sensor", "sensorIndex": 0, "tagName": "U"}]}, True),
    ("to_connect", {"connections": []}, False),
    ("to_connect", {"name": "A", "connections": [{"role": "actor", "tagName": "T", "compile": True}]}, False),
    ("to_connect", {"name": "A", "role": "actor", "connections": [{"role": "actor", "tagName": "T"}]}, False),
    # Technology-object copies (TechnologyCopyRules.ValidatePayload): 1..32 named copies, numbers 1..59999, no unknown field.
    ("to_copy", {"technologyPath": "/p/technology/Axis_1", "copies": [{"name": "Axis_2", "number": 301}, {"name": "Axis_3"}]}, True),
    ("to_copy", {"name": "Axis_1", "copies": [{"name": "Axis_2"}], "targetGroupPath": "/p/technology/groups/Line", "createTargetGroup": True}, True),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A"}], "keepDriveConnection": True, "acknowledgeSharedDriveConnection": True}, True),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A"}], "keepDriveConnection": False}, True),
    ("to_copy", {"technologyPath": "x", "copies": []}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A", "number": 0}]}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A", "number": 60000}]}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": " A"}]}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A", "group": "g"}]}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A"}], "compile": True}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A"}], "keepDriveConnection": True}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A"}], "acknowledgeSharedDriveConnection": True}, False),
    ("to_copy", {"technologyPath": "x", "copies": [{"name": "A"}], "createTargetGroup": True}, False),
    ("to_copy", {"copies": [{"name": "A"}]}, False),
    # Drive copy with its technology objects (DriveTechnologyCopyRules.Parse): the device part is hardware_copy_device's.
    ("drive_copy_with_technology_objects", {"sourceHardwarePath": "/projects/P/devices/D", "copies": [{"name": "D2", "headModuleName": "A2", "ipAddress": "192.168.0.2", "subnetName": "S",
        "technologyConnections": [{"technologyPath": "/p/technology/Axis", "role": "sensor", "sensorIndex": 0, "inputAddress": 8, "outputAddress": 8}], "technologyNames": {"/p/technology/Axis": "Axis_2"}}]}, True),
    ("drive_copy_with_technology_objects", {"sourceHardwarePath": "x", "copies": [{"name": "D2", "headModuleName": "A2", "ipAddress": "192.168.0.2", "subnetName": "S"}], "technologyObjects": ["/p/technology/Axis"], "includeSharedTo": True,
        "sharedToTargetCopy": {"/p/technology/Shared": ["D2"]}, "technologyTargetGroupPath": "/p/technology/groups/G"}, True),
    ("drive_copy_with_technology_objects", {"sourceHardwarePath": "x", "copies": []}, False),
    ("drive_copy_with_technology_objects", {"sourceHardwarePath": "x", "copies": [{"name": "D2", "headModuleName": "A2", "ipAddress": "192.168.0.2", "subnetName": "S"}], "replaceExisting": True}, False),
    ("drive_copy_with_technology_objects", {"sourceHardwarePath": "x", "copies": [{"name": "D2", "headModuleName": "A2", "ipAddress": "192.168.0.2", "subnetName": "S", "technologyConnections": [{"role": "actor"}]}]}, False),
    ("drive_copy_with_technology_objects", {"copies": [{"name": "D2", "headModuleName": "A2", "ipAddress": "192.168.0.2", "subnetName": "S"}]}, False),
    # Scalar drive writes (DriveParameterSetRules.Items): one drive object, or items of one drive object each, nothing beside items.
    ("drive_parameter_set", {"hardwarePath": "x", "driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "expected": {"kind": "scalar"}, "value": 20}]}, True),
    ("drive_parameter_set", {"items": [{"hardwarePath": "/projects/p/devices/S210_1/items/Drive", "driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "expected": {}, "value": 20}]},
                                       {"hardwarePath": "/projects/p/devices/S210_2/items/Drive", "driveObjectIndex": 0, "parameters": [{"name": "p1521[0]", "expected": {}, "value": -20}]}]}, True),
    ("drive_parameter_set", {"items": []}, False),
    ("drive_parameter_set", {"items": [{"hardwarePath": "x", "driveObjectNumber": 2}]}, False),
    ("drive_parameter_set", {"items": [{"driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "expected": {}, "value": 20}]}]}, False),
    ("drive_parameter_set", {"items": [{"hardwarePath": "x", "driveObjectNumber": 2, "driveObjectIndex": 0, "parameters": [{"name": "p1520[0]", "expected": {}, "value": 20}]}]}, False),
    ("drive_parameter_set", {"items": [{"hardwarePath": "x", "driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "expected": {}, "value": 20}], "items": []}]}, False),
    ("drive_parameter_set", {"items": [{"hardwarePath": "x", "driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "expected": {}, "value": 20}]}], "scopePath": "/p/plc/CPU"}, False),
    ("drive_parameter_set", {"hardwarePath": "x", "driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "expected": {}, "value": 20}],
                             "items": [{"hardwarePath": "y", "driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "expected": {}, "value": 20}]}]}, False),
    ("drive_parameter_set", {"items": [{"hardwarePath": "x", "driveObjectNumber": 2, "parameters": [{"name": "p1520[0]", "value": 20}]}]}, False),
    # BICO rows (DriveBicoRules.Rows): one { target, source } or items of them; a p-parameter target; three source forms.
    ("drive_parameter_connect", {"target": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "p840[0]"}, "source": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "r722.0"}}, True),
    ("drive_parameter_connect", {"items": [{"target": {"hardwarePath": "x", "driveObjectNumber": 2, "name": "p1070[0]"}, "source": {"constant": 0.5}},
                                           {"target": {"hardwarePath": "x", "driveObjectNumber": 2, "name": "p844[0]"}, "source": {"disconnect": True}}]}, True),
    ("drive_parameter_connect", {"target": {"hardwarePath": "x", "driveObjectNumber": 1, "name": "c1055[0]"}, "source": {"hardwarePath": "x", "driveObjectNumber": 1, "name": "r2050[0].7"}}, True),
    ("drive_parameter_connect", {"target": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "r722.0"}, "source": {"constant": 0}}, False),
    ("drive_parameter_connect", {"target": {"hardwarePath": "x", "driveObjectIndex": 0, "driveObjectNumber": 1, "name": "p840[0]"}, "source": {"constant": 0}}, False),
    ("drive_parameter_connect", {"target": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "p840[0]"}, "source": {"disconnect": False}}, False),
    ("drive_parameter_connect", {"target": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "p840[0]"}, "source": {"constant": "1"}}, False),
    ("drive_parameter_connect", {"target": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "p840[0]"}, "source": {"constant": 1, "disconnect": True}}, False),
    ("drive_parameter_connect", {"items": [], }, False),
    ("drive_parameter_connect", {"items": [{"target": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "p840[0]"}, "source": {"constant": 0}}],
                                 "target": {"hardwarePath": "x", "driveObjectIndex": 0, "name": "p844[0]"}}, False),
    # Hardware and connections.
    ("hardware_shared_device_access", {"hardwarePath": "x", "accessType": "OutsideOfProject", "externalIoControllers": 2}, True),
    ("connection_delete", {"hardwarePath": "x", "connectionName": "c", "connectionId": "5"}, True),
    ("network_configure", {"hardwarePath": "x", "subnetName": "PN", "disconnect": False}, True),
    ("network_configure", {"hardwarePath": "x", "subnetName": "PN", "disconnect": True}, False),
    ("network_mrp_set", {"hardwarePath": "x", "role": "Client", "createDomain": False}, True),
    # Cabling list (PnTopologyRules.ParseLinks): items only, each end a path or device+port, no unknown field.
    ("hardware_port_connect", {"items": [{"device": "D", "port": "Port_1", "partnerHardwarePath": "p"}, {"hardwarePath": "a", "partnerDevice": "B", "partnerPort": "PN/Port_2"}]}, True),
    ("hardware_port_connect", {"items": [{"device": "D", "partnerDevice": "B", "partnerPort": "Port_1"}]}, False),
    ("hardware_port_connect", {"items": [{"hardwarePath": "a"}]}, False),
    ("hardware_port_connect", {"items": [{"hardwarePath": "a", "partnerHardwarePath": "b", "cableLength": 5}]}, False),
    ("hardware_port_connect", {"items": [{"hardwarePath": "a", "partnerHardwarePath": "b"}], "hardwarePath": "c"}, False),
    ("hardware_port_connect", {"items": []}, False),
    ("hardware_port_disconnect", {"items": [{"hardwarePath": "a", "partnerHardwarePath": "b"}]}, False),
    ("hardware_attributes", {"hardwarePath": "x", "attributes": {"DeviceReplacementWithoutExchangeableMedium": False, "OverwriteDeviceNames": False}}, True),
    ("hardware_attributes", {"hardwarePath": "x", "attributes": {"Failsafe_FSourceAddress": 1}}, False),
    # Graphical edits (EngineeringSources.cs).
    ("graphical_network_insert", {"blockName": "A", "compileUnitXml": "<x/>"}, False),
    ("graphical_network_patch", {"blockName": "A", "networkId": "1"}, False),
    # Tags (TagBatchRules.cs, SafetyTagRenameRules.cs, TagTableRowRules.cs).
    ("tag_set", {"items": [{"tagTableName": "T", "memberName": "a", "attributes": {"Name": "b"}}], "scopePath": "x"}, True),
    ("tag_set", {"items": [{"tagTableName": "T", "memberName": "a", "attributes": {"Name": "b"}, "scopePath": "s"}]}, False),
    ("tag_set", {"tagTableName": "T", "memberName": "a", "attributes": {"Name": "b", "DataTypeName": "Int"}, "safetyAcknowledged": True}, False),
    ("tag_table_import_xml", {"tagTableName": "T", "tags": [{"name": "x", "dataType": "Bool", "logicalAddress": "%E0.0"}]}, True),
    ("tag_table_import_xml", {"tagTableName": "T", "tags": [{"name": "x", "dataType": "Bool", "logicalAddress": "%I0.9"}]}, False),
    # Sources, VCI, OPC UA, HMI and Test Suite.
    ("source_upsert", {"language": "scl", "source": "x", "expectedBlockNames": ["A"]}, True),
    ("source_upsert", {"language": "SIMATIC_SD", "source": "x", "expectedBlockNames": ["A", "B"]}, False),
    ("source_upsert", {"language": "SIMATIC_SD", "source": "x", "resources": "MultiLingualTexts:", "expectedBlockNames": ["A"]}, True),
    ("source_upsert", {"language": "SCL", "source": "x", "resources": "MultiLingualTexts:", "expectedBlockNames": ["A"]}, False),
    # Patch mode (SourcePatchRules.cs, OpennessSession.SourcePatch.cs): the worker generates the block's source itself.
    ("source_upsert", {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": None}]}}, True),
    ("source_upsert", {"blockName": "A", "language": "awl", "expectedBlockNames": ["A"], "patch": {"baseSha256": "a" * 64, "edits": [{"line": 2, "expected": "", "insertAfter": ["y"]}]}}, True),
    ("source_upsert", {"blockPath": "/b", "source": "x", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": "y"}]}}, False),
    ("source_upsert", {"patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": "y"}]}}, False),
    ("source_upsert", {"blockPath": "/b", "language": "SIMATIC_SD", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": "y"}]}}, False),
    ("source_upsert", {"blockPath": "/b", "expectedBlockNames": ["A", "B"], "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": "y"}]}}, False),
    ("source_upsert", {"blockPath": "/b", "patch": {"baseSha256": "a" * 63, "edits": [{"line": 1, "expected": "x", "text": "y"}]}}, False),
    ("source_upsert", {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": []}}, False),
    ("source_upsert", {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 0, "expected": "x", "text": "y"}]}}, False),
    ("source_upsert", {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x"}]}}, False),
    ("source_upsert", {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": "y\nz"}]}}, False),
    ("source_upsert", {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": "y"}], "source": "x"}}, False),
    # Batches (ChangeBatchRules.RequireDistinctBlocks): one source or patch per item, never SIMATIC_SD, never nested.
    ("source_upsert", {"scopePath": "/s", "items": [{"language": "SCL", "source": "x", "expectedBlockNames": ["A"]},
                                                     {"blockPath": "/b", "patch": {"baseSha256": "a" * 64, "edits": [{"line": 1, "expected": "x", "text": "y"}]}}]}, True),
    ("source_upsert", {"items": [{"language": "SIMATIC_SD", "source": "x", "expectedBlockNames": ["A"]}]}, False),
    ("source_upsert", {"items": [{"language": "SCL", "source": "x", "expectedBlockNames": ["A"], "items": []}]}, False),
    ("source_upsert", {"language": "SCL", "items": [{"language": "SCL", "source": "x", "expectedBlockNames": ["A"]}]}, False),
    ("source_upsert", {"items": []}, False),
    # block_import_xml batches (ChangeBatchRules): one document per item, each in its own group; no safety flag inside items.
    ("block_import_xml", {"scopePath": "/s", "items": [{"xml": "<Document />", "expectedBlockNames": ["A", "B"], "groupPath": "groups/G1"},
                                                        {"xmlRef": "upload:x", "expectedBlockNames": ["C"]}]}, True),
    ("block_import_xml", {"items": [{"xml": "<Document />", "expectedBlockNames": ["A"], "safetyAcknowledged": True}]}, False),
    ("block_import_xml", {"items": [{"xml": "<Document />", "expectedBlockNames": ["A"], "items": []}]}, False),
    ("block_import_xml", {"items": [{"expectedBlockNames": ["A"]}]}, False),
    ("block_import_xml", {"xml": "<Document />", "expectedBlockNames": ["A"], "items": [{"xml": "<Document />", "expectedBlockNames": ["B"]}]}, False),
    ("block_import_xml", {"items": []}, False),
    ("vci_synchronize", {"workspacePath": "w", "direction": "ProjectToWorkspace", "objectPath": "o", "allMappedObjects": False}, True),
    ("vci_synchronize", {"workspacePath": "w", "direction": "ProjectToWorkspace"}, False),
    ("opcua_server_settings_set", {"guestAccess": {"expected": False, "value": True}}, False),
    ("opcua_server_settings_set", {"port": {"expected": 4840, "value": 4841}}, True),
    ("hmi_text_list_import", {"schemaVersion": 1, "target": HMI_DEVICE, "expectedContentHash": "a" * 64, "recordId": "b" * 64}, True),
    ("hmi_text_list_import", {"schemaVersion": 1, "target": HMI_DEVICE, "expectedContentHash": "a" * 64, "recordId": "rec-1"}, False),
    ("testsuite_application_import", {"sourcePath": "C:/a.tat", "expectedTestCaseNames": ["x"]}, True),
    ("testsuite_application_import", {"sourcePath": "C:/a.tat", "expectedTestSetNames": ["x"]}, False),
    ("plc_compile", {}, True),
    ("plc_compile", {"a": 1}, False),
    # F-block route (SafetyEditRules.cs): safetyAcknowledged true on a single edit, never beside items; safetyCredential only with it.
    ("graphical_operand_set", {"blockName": "F_Main", "networkId": "3", "accessUid": "21", "components": ["Ack"], "safetyAcknowledged": True}, True),
    ("graphical_operand_set", {"blockName": "F_Main", "networkId": "3", "accessUid": "21", "components": ["Ack"], "safetyAcknowledged": False}, False),
    ("graphical_network_patch", {"items": [{"blockName": "F_Main", "networkId": "3", "removeUids": ["21"]}], "safetyAcknowledged": True}, False),
    ("block_delete", {"blockName": "F_Old", "safetyAcknowledged": True, "dependencyPolicy": "rejectReferenced"}, True),
    ("block_delete", {"blockName": "F_Old", "safetyAcknowledged": True, "safetyCredential": {
        "schemaVersion": "protected-credential-reference.v1", "vaultId": "0" * 31 + "1", "credentialId": "0" * 31 + "2",
        "bindingSha256": "a" * 64, "cipherSha256": "b" * 64}}, True),
    ("block_delete", {"blockName": "F_Old", "safetyCredential": {
        "schemaVersion": "protected-credential-reference.v1", "vaultId": "0" * 31 + "1", "credentialId": "0" * 31 + "2",
        "bindingSha256": "a" * 64, "cipherSha256": "b" * 64}}, False),
    ("block_delete", {"blockName": "F_Old", "safetyAcknowledged": True, "safetyCredential": "plaintext"}, False),
    ("block_import_xml", {"xml": "<Document />", "expectedBlockNames": ["F_Main"], "safetyAcknowledged": True}, True),
    # Drive commissioning kinds (DriveActivationRules.Parse): acknowledged, one handle, pinned states and FunctionKeys, items beside the acknowledgement.
    ("drive_activation_set", {"hardwarePath": "/d", "driveObjectNumber": 2, "state": "inactive", "acknowledgeCommissioningEffect": True}, True),
    ("drive_activation_set", {"hardwarePath": "/d", "driveObjectNumber": 2, "state": "inactive"}, False),
    ("drive_activation_set", {"hardwarePath": "/d", "driveObjectNumber": 2, "state": "inactive", "acknowledgeCommissioningEffect": False}, False),
    ("drive_activation_set", {"hardwarePath": "/d", "driveObjectNumber": 2, "state": "off", "acknowledgeCommissioningEffect": True}, False),
    ("drive_activation_set", {"hardwarePath": "/d", "driveObjectNumber": 2, "driveObjectIndex": 0, "state": "active", "acknowledgeCommissioningEffect": True}, False),
    ("drive_activation_set", {"acknowledgeCommissioningEffect": True, "items": [{"hardwarePath": "/d", "driveObjectIndex": 0, "state": "deactivatedAndNotPresent", "expectedState": "active"}]}, True),
    ("drive_activation_set", {"items": [{"hardwarePath": "/d", "driveObjectIndex": 0, "state": "active"}]}, False),
    ("drive_activation_set", {"acknowledgeCommissioningEffect": True, "items": [{"hardwarePath": "/d", "driveObjectIndex": 0, "state": "active", "acknowledgeCommissioningEffect": True}]}, False),
    ("drive_function_in_use_set", {"hardwarePath": "/d", "driveObjectNumber": 1, "function": "BasicPositioner", "state": "active", "acknowledgeCommissioningEffect": True}, True),
    ("drive_function_in_use_set", {"hardwarePath": "/d", "driveObjectNumber": 1, "function": "SafeTorqueOff", "state": "active", "acknowledgeCommissioningEffect": True}, False),
    ("drive_function_in_use_set", {"hardwarePath": "/d", "driveObjectNumber": 1, "function": "TechnologyController", "state": "deactivatedAndNotPresent", "acknowledgeCommissioningEffect": True}, False),
    # Safety checksum recalculation (DriveSafetyChecksumRules.Parse): one handle, items beside emptyAcknowledged, no parameter list.
    ("drive_safety_checksum_recalculate", {"hardwarePath": "/d", "driveObjectNumber": 1}, True),
    ("drive_safety_checksum_recalculate", {"hardwarePath": "/d", "driveObjectIndex": 0, "emptyAcknowledged": True}, True),
    ("drive_safety_checksum_recalculate", {"hardwarePath": "/d"}, False),
    ("drive_safety_checksum_recalculate", {"hardwarePath": "/d", "driveObjectNumber": 1, "parameters": ["p9601"]}, False),
    ("drive_safety_checksum_recalculate", {"items": [{"hardwarePath": "/d", "driveObjectNumber": 1}], "emptyAcknowledged": False}, True),
    ("drive_safety_checksum_recalculate", {"items": [{"hardwarePath": "/d", "driveObjectNumber": 1, "emptyAcknowledged": True}]}, False),
    ("drive_safety_checksum_recalculate", {"items": []}, False),
    # Device generation change (DeviceGenerationRules.Parse): an exact device path, a target identifier with firmware, known loss classes.
    ("device_generation_change", {"hardwarePath": "/projects/P/devices/D", "targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2/4.7.14"}, True),
    ("device_generation_change", {"hardwarePath": "/projects/P/devices/D", "targetTypeIdentifier": "OrderNumber:6SL5140-3MA00-0Axx/V6.6/S220", "route": "recreate", "unprofiledAcknowledged": True, "acceptLoss": ["parameters", "ports"]}, True),
    ("device_generation_change", {"hardwarePath": "/projects/P/devices/D", "targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2"}, False),
    ("device_generation_change", {"hardwarePath": "/projects/P/devices/D", "targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2/4.7.14", "route": "swap"}, False),
    ("device_generation_change", {"hardwarePath": "/projects/P/devices/D", "targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2/4.7.14", "acceptLoss": ["dccCharts"]}, False),
    ("device_generation_change", {"hardwarePath": "/projects/P/devices/D", "targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2/4.7.14", "acceptLoss": ["ports", "ports"]}, False),
    ("device_generation_change", {"targetTypeIdentifier": "OrderNumber:6SL3210-1KE11-8UF2/4.7.14"}, False),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": ["/projects/p/devices/A"], "acknowledgeReplace": True}, True),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": ["/projects/p/devices/A"], "acknowledgeReplace": True,
                                      "telegrams": "reference", "acceptAddressChange": True, "acknowledgedTags": ["/t"], "compareParameters": ["p1082[0]"]}, True),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": ["/projects/p/devices/A"]}, False),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": ["/projects/p/devices/A"], "acknowledgeReplace": False}, False),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": [], "acknowledgeReplace": True}, False),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": ["/projects/p/devices/A", "/projects/p/devices/A"], "acknowledgeReplace": True}, False),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": ["/projects/p/devices/A"], "acknowledgeReplace": True, "telegrams": "both"}, False),
    ("drive_replace_from_reference", {"referenceHardwarePath": "/projects/p/devices/R", "targetHardwarePaths": ["/projects/p/devices/A"], "acknowledgeReplace": True, "compareParameters": ["speed"]}, False),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "driveObjectIndex": 0, "telegram": "MainTelegram", "address": "Input", "expectedStartAddress": 256, "startAddress": 528}],
                                 "acceptAddressChange": True}, True),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "driveObjectNumber": 2, "telegram": "SupplementaryTelegram#2", "address": "Output", "expectedStartAddress": 256, "startAddress": 528}],
                                 "acceptAddressChange": True, "acknowledgedTags": ["/t"]}, True),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "driveObjectIndex": 0, "telegram": "MainTelegram", "address": "Input", "expectedStartAddress": 256, "startAddress": 528}]}, False),
    ("drive_address_band_move", {"moves": [], "acceptAddressChange": True}, False),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "telegram": "MainTelegram", "address": "Input", "expectedStartAddress": 256, "startAddress": 528}], "acceptAddressChange": True}, False),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "driveObjectIndex": 0, "telegram": "SafetyTelegram", "address": "Input", "expectedStartAddress": 256, "startAddress": 528}], "acceptAddressChange": True}, False),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "driveObjectIndex": 0, "telegram": "MainTelegram", "address": "Diagnosis", "expectedStartAddress": 256, "startAddress": 528}], "acceptAddressChange": True}, False),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "driveObjectIndex": 0, "telegram": "MainTelegram", "address": "Input", "expectedStartAddress": 256, "startAddress": -2}], "acceptAddressChange": True}, False),
    ("drive_address_band_move", {"moves": [{"hardwarePath": "/d", "driveObjectIndex": 0, "telegram": "MainTelegram", "address": "Input", "expectedStartAddress": 256, "startAddress": 528, "isIoDevice": False}], "acceptAddressChange": True}, False),
]

# Inline kinds without an example yet, each with the reason. A kind leaves this list by getting an example.
NO_EXAMPLE_YET = {
    # The payload carries a whole exported document; a short real one does not exist.
    "block_import_xml": "inline SimaticML block document",
    "plc_type_import_xml": "inline SimaticML type document",
    "safety_import_xml": "inline SimaticML F-block document",
    "graphical_network_insert": "inline SimaticML compile unit",
    # A required field is an opaque handle another tool issues; no fixture literal shows its form.
    "certificate_import": "uploadRef of a committed upload",
    "graph_import": "graphRef of a reviewed GRAPH document",
    "software_unit_create_from": "libraryId and masterCopyPath of an open library",
    "db_snapshot_create": "downloadTicket of an owned simulation",
    "db_snapshot_load_actual": "downloadTicket and a reviewed snapshot record",
    "simulation_download_online": "downloadTicket of an owned simulation",
    "vci_workspace_create": "VCI group path from the worker's inventory",
    "vci_workspace_delete": "VCI workspace path from the worker's inventory",
    "vci_mapping_add": "VCI workspace path from the worker's inventory",
    "vci_mapping_remove": "VCI workspace path from the worker's inventory",
    "vci_synchronize": "VCI workspace path from the worker's inventory",
    "vci_conflict_resolve": "VCI workspace path, comparison record and package id",
    # Each entry guards on the value observed on the target, in the form the read tool reports it.
    "drive_motor_configure": "expected nameplate values as observed on the drive",
    "drive_parameter_set": "expected parameter values as observed on the drive",
    "drive_telegram_set": "expectedTelegrams rows as observed on the drive",
    "safety_fparameter_set": "F-parameter names and expected values as observed on the module",
    "hardware_channel_attributes": "channel values in the native form the hardware read reports",
    # The replacement must be a catalog identifier compatible with the module it replaces; no harness literal pairs the two.
    "hardware_replace": "a compatible catalog typeIdentifier for the replaced module",
    # Valid for the parser, but V21 declares every allowlisted attribute read-only (qualify_project_settings.py).
    "project_attributes_set": "always refused on V21 with AttributeNotWritable",
}


def declared_properties(schema):
    """Property names a kind declares on its payload object, through allOf/oneOf/anyOf, if/then/else and local $ref."""
    names = set(schema.get("properties", {}))
    for word in ("allOf", "oneOf", "anyOf"):
        for part in schema.get(word, []):
            names |= declared_properties(part)
    for word in ("if", "then", "else"):
        if isinstance(schema.get(word), dict):
            names |= declared_properties(schema[word])
    if "$ref" in schema:
        names |= declared_properties(DOCUMENT["$defs"][schema["$ref"].rsplit("/", 1)[-1]])
    return names


class ChangePayloadSchemaTests(unittest.TestCase):
    def test_document_is_valid_and_every_definition_resolves(self):
        Draft202012Validator.check_schema(DOCUMENT)
        for name in DOCUMENT["$defs"]:
            Draft202012Validator({"$ref": "#/$defs/" + name, "$defs": DOCUMENT["$defs"]}).is_valid({})

    def test_schemas_agree_with_the_worker_rules(self):
        for kind, payload, accepted in CASES:
            with self.subTest(kind=kind, payload=payload):
                validator = Draft202012Validator({"$ref": "#/$defs/" + kind, "$defs": DOCUMENT["$defs"]})
                self.assertEqual(accepted, validator.is_valid(payload))

    def test_every_change_kind_is_covered_once(self):
        catalog = json.loads((ROOT / "contracts/feature-catalog.v1.json").read_text(encoding="utf-8"))
        kinds = {feature["changeKind"] for feature in catalog["features"] if feature.get("changeKind")}
        inline = {name for name in DOCUMENT["$defs"] if not name.startswith("common.")}
        external = set(DOCUMENT["x-external-payloads"])
        self.assertEqual(kinds, inline | external)
        self.assertFalse(inline & external)

    def test_every_example_is_a_valid_payload_of_its_kind(self):
        for kind, schema in DOCUMENT["$defs"].items():
            validator = Draft202012Validator({"$ref": "#/$defs/" + kind, "$defs": DOCUMENT["$defs"]})
            for example in schema.get("examples", []):
                with self.subTest(kind=kind, example=example):
                    self.assertEqual([], [error.message for error in validator.iter_errors(example)])
                    # Kinds that ignore unknown fields would accept a misspelled one; an example uses declared fields only.
                    self.assertFalse(set(example) - declared_properties(schema))
                    # A batch item takes the fields of the single edit (the first oneOf branch).
                    for item in example.get("items") or []:
                        self.assertFalse(set(item) - declared_properties(schema["oneOf"][0]))

    def test_every_inline_kind_has_an_example_or_a_reason(self):
        inline = {name for name in DOCUMENT["$defs"] if not name.startswith("common.")}
        with_examples = {name for name in inline if DOCUMENT["$defs"][name].get("examples")}
        self.assertEqual(inline - with_examples, set(NO_EXAMPLE_YET))
        self.assertFalse([name for name in DOCUMENT["$defs"] if name.startswith("common.") and "examples" in DOCUMENT["$defs"][name]])

    def test_examples_use_synthetic_names_only(self):
        text = json.dumps([schema.get("examples", []) for schema in DOCUMENT["$defs"].values()])
        self.assertNotIn("Users", text)
        for value in re.findall(r'"([A-Za-z]:[^"]*)"', text):
            self.assertTrue(value.startswith("C:/TiaMcpFixture/"), value)


if __name__ == "__main__":
    unittest.main()
