#!/usr/bin/env python3
"""WS6: blender_normalize export must fail closed + verify morph/skin/anim payload after export.

Pure-Python tests: no bpy / Blender executable required.  They exercise the real
blender_normalize.py functions with synthetic GLB fixtures and a fake bpy module.
"""
import copy
import shutil
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parent))
import _util  # noqa: E402

bn = _util.load_module_from_path("ws6_blender_normalize", _util.ASSET_COMPILER / "blender" / "blender_normalize.py")


def _passing_gltf():
    return {
        "asset": {"version": "2.0", "generator": "ws6-unit-test"},
        "scene": 0,
        "scenes": [{"nodes": [0, 1, 2]}],
        "nodes": [
            {"name": "Body", "mesh": 0, "skin": 0},
            {"name": "Plain", "mesh": 1},
            {"name": "Rig"},
        ],
        "meshes": [
            {"name": "Body",
             "primitives": [
                 {"attributes": {"POSITION": 0}, "targets": [{"POSITION": 1}, {"POSITION": 2}]},
                 {"attributes": {"POSITION": 3}, "targets": [{"POSITION": 4}, {"POSITION": 5}]},
             ],
             "extras": {"targetNames": ["Blink", "Smile"]},
             "weights": [0.0, 0.0]},
            {"name": "Plain", "primitives": [{"attributes": {"POSITION": 6}}]},
        ],
        "skins": [{"name": "Rig", "joints": [2, 3]}],
        "animations": [
            {"name": "Idle", "channels": [{"sampler": 0, "target": {"node": 2, "path": "rotation"}}], "samplers": []},
            {"name": "Wave", "channels": [{"sampler": 0, "target": {"node": 2, "path": "translation"}}], "samplers": []},
        ],
    }


def _expected():
    return {
        "morph": {"meshCount": 1, "keyCount": 2,
                  "meshes": [{"object": "Body", "keys": ["Blink", "Smile"]}]},
        "skin": {"skinnedMeshCount": 1, "armatureCount": 1, "jointCount": 2},
        "animation": {"actionCount": 2, "actions": ["Idle", "Wave"]},
    }


class ExportVerificationTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="ws6_bn_"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)

    def _write(self, gltf, name="model.glb"):
        return _util.write_glb(self.tmp / name, gltf)

    def test_matching_glb_passes_and_reports_counts(self):
        out = _util.write_glb(self.tmp / "ok.glb", _passing_gltf())
        audit = bn.assert_export_preserved(out, _expected())
        self.assertEqual(audit["actual"]["morph"]["meshCount"], 1)
        self.assertEqual(audit["actual"]["morph"]["keyCount"], 2)
        self.assertEqual(audit["actual"]["skin"],
                         {"armatureCount": 1, "skinnedMeshCount": 1, "jointCount": 2})
        self.assertEqual(audit["actual"]["animation"]["count"], 2)
        self.assertEqual(audit["expected"], _expected())

    def test_empty_scene_expectation_passes_only_when_glb_is_empty(self):
        gltf = {"asset": {"version": "2.0"}, "nodes": [], "meshes": [], "skins": [], "animations": []}
        out = _util.write_glb(self.tmp / "empty.glb", gltf)
        expected = {"morph": {"meshCount": 0, "keyCount": 0, "meshes": []},
                    "skin": {"skinnedMeshCount": 0, "armatureCount": 0, "jointCount": 0},
                    "animation": {"actionCount": 0, "actions": []}}
        audit = bn.assert_export_preserved(out, expected)
        self.assertEqual(audit["actual"]["morph"]["keyCount"], 0)
        self.assertEqual(audit["actual"]["animation"]["count"], 0)

    def test_morph_dropped_fails_closed(self):
        gltf = copy.deepcopy(_passing_gltf())
        for prim in gltf["meshes"][0]["primitives"]:
            prim.pop("targets")
        gltf["meshes"][0].pop("extras")
        out = self._write(gltf)
        with self.assertRaises(bn.ExportVerificationError) as ctx:
            bn.assert_export_preserved(out, _expected())
        msg = str(ctx.exception)
        self.assertIn("morph targets: expected 2, got 0", msg)
        self.assertIn("morph meshes: expected 1, got 0", msg)

    def test_skin_dropped_fails_closed(self):
        gltf = copy.deepcopy(_passing_gltf())
        gltf.pop("skins")
        for n in gltf["nodes"]:
            n.pop("skin", None)
        out = self._write(gltf)
        with self.assertRaises(bn.ExportVerificationError) as ctx:
            bn.assert_export_preserved(out, _expected())
        msg = str(ctx.exception)
        self.assertIn("skins: expected 1, got 0", msg)
        self.assertIn("skinned mesh nodes: expected 1, got 0", msg)
        self.assertIn("skin joints: expected 2, got 0", msg)

    def test_animations_dropped_fails_closed(self):
        gltf = copy.deepcopy(_passing_gltf())
        gltf["animations"] = []
        out = self._write(gltf)
        with self.assertRaises(bn.ExportVerificationError) as ctx:
            bn.assert_export_preserved(out, _expected())
        self.assertIn("animations: expected 2, got 0", str(ctx.exception))

    def test_uneven_per_primitive_morph_targets_fail(self):
        gltf = copy.deepcopy(_passing_gltf())
        prims = gltf["meshes"][0]["primitives"]
        prims[1]["targets"] = prims[1]["targets"][:1]
        out = self._write(gltf)
        with self.assertRaises(bn.ExportVerificationError) as ctx:
            bn.assert_export_preserved(out, _expected())
        self.assertIn("uneven across primitives", str(ctx.exception))

    def test_morph_target_name_change_fails(self):
        gltf = copy.deepcopy(_passing_gltf())
        gltf["meshes"][0]["extras"]["targetNames"] = ["Blink", "Wink"]
        out = self._write(gltf)
        with self.assertRaises(bn.ExportVerificationError) as ctx:
            bn.assert_export_preserved(out, _expected())
        msg = str(ctx.exception)
        self.assertIn("morph target names differ", msg)
        self.assertIn("Smile", msg)

    def test_morph_targets_without_targetNames_fail(self):
        gltf = copy.deepcopy(_passing_gltf())
        gltf["meshes"][0].pop("extras")
        out = self._write(gltf)
        with self.assertRaises(bn.ExportVerificationError) as ctx:
            bn.assert_export_preserved(out, _expected())
        self.assertIn("extras.targetNames", str(ctx.exception))

    def test_animation_without_channels_fails(self):
        gltf = copy.deepcopy(_passing_gltf())
        gltf["animations"][1]["channels"] = []
        out = self._write(gltf)
        with self.assertRaises(bn.ExportVerificationError) as ctx:
            bn.assert_export_preserved(out, _expected())
        self.assertIn("has no channels", str(ctx.exception))

    def test_read_glb_json_rejects_non_glb_and_truncated(self):
        bad = self.tmp / "bad.glb"
        bad.write_bytes(b"not a glb file at all, definitely")
        with self.assertRaises(bn.ExportVerificationError):
            bn.read_glb_json(bad)
        good = _util.glb_bytes(_passing_gltf())
        trunc = self.tmp / "trunc.glb"
        trunc.write_bytes(good[: len(good) // 2])
        with self.assertRaises(bn.ExportVerificationError):
            bn.read_glb_json(trunc)


class _FakeExportOp:
    def __init__(self, error=None):
        self.calls = []
        self.error = error

    def __call__(self, **kwargs):
        self.calls.append(kwargs)
        if self.error is not None:
            raise self.error
        return {"FINISHED"}


class ExportModelNoFallbackTests(unittest.TestCase):
    def _install_fake_bpy(self, error=None):
        op = _FakeExportOp(error)
        old = bn.bpy
        bn.bpy = SimpleNamespace(ops=SimpleNamespace(export_scene=SimpleNamespace(gltf=op)))
        self.addCleanup(setattr, bn, "bpy", old)
        return op

    def test_typeerror_propagates_and_there_is_no_minimal_retry(self):
        err = TypeError('Converting py args to operator properties: keyword "export_morph" unrecognized')
        op = self._install_fake_bpy(err)
        out = Path("unused.glb")
        with self.assertRaises(TypeError) as ctx:
            bn.export_model(out)
        self.assertIn("export_morph", str(ctx.exception))
        self.assertEqual(len(op.calls), 1, "export_model must NOT retry with a minimal kwarg set")
        self.assertEqual(op.calls[0]["filepath"], str(out))
        self.assertIs(op.calls[0]["export_skins"], True)
        self.assertIs(op.calls[0]["export_morph"], True)
        self.assertIs(op.calls[0]["export_animations"], True)

    def test_success_issues_one_call_with_full_payload_kwargs(self):
        op = self._install_fake_bpy(None)
        out = Path("ok.glb")
        bn.export_model(out)
        self.assertEqual(len(op.calls), 1)
        kw = op.calls[0]
        self.assertEqual(kw["export_format"], "GLB")
        self.assertIs(kw["export_yup"], True)
        self.assertIs(kw["export_skins"], True)
        self.assertIs(kw["export_morph"], True)
        self.assertIs(kw["export_animations"], True)


class SnapshotExpectationTests(unittest.TestCase):
    def _install_scene(self):
        arm = SimpleNamespace(name="Rig", type="ARMATURE")
        arm.data = SimpleNamespace(bones=[object(), object(), object()])
        body = SimpleNamespace(
            name="Body", type="MESH",
            data=SimpleNamespace(shape_keys=SimpleNamespace(key_blocks=[
                SimpleNamespace(name="Basis"), SimpleNamespace(name="Blink"), SimpleNamespace(name="Smile")])),
            modifiers=[SimpleNamespace(type="ARMATURE", object=arm)])
        face = SimpleNamespace(
            name="Face", type="MESH",
            data=SimpleNamespace(shape_keys=SimpleNamespace(key_blocks=[
                SimpleNamespace(name="Basis"), SimpleNamespace(name="Blink")])),
            modifiers=[SimpleNamespace(type="ARMATURE", object=arm)])
        plain = SimpleNamespace(name="Plain", type="MESH", data=SimpleNamespace(shape_keys=None), modifiers=[])
        fake = SimpleNamespace(data=SimpleNamespace(
            objects=[arm, body, face, plain],
            actions=[SimpleNamespace(name="Idle"), SimpleNamespace(name="Wave")]))
        old = bn.bpy
        bn.bpy = fake
        self.addCleanup(setattr, bn, "bpy", old)
        return fake

    def test_snapshot_counts_morphs_skins_joints_actions(self):
        self._install_scene()
        snap = bn.snapshot_export_expectations()
        self.assertEqual(snap["morph"]["meshCount"], 2)
        self.assertEqual(snap["morph"]["keyCount"], 3)
        self.assertEqual([(m["object"], m["keys"]) for m in snap["morph"]["meshes"]],
                         [("Body", ["Blink", "Smile"]), ("Face", ["Blink"])])
        # two skinned meshes share ONE armature: 1 skin, 2 skinned nodes, 3 joints
        self.assertEqual(snap["skin"], {"skinnedMeshCount": 2, "armatureCount": 1, "jointCount": 3})
        self.assertEqual(snap["animation"], {"actionCount": 2, "actions": ["Idle", "Wave"]})

    def test_snapshot_deduplicates_linked_mesh_data_for_morphs(self):
        # Two objects instancing ONE shape-key mesh datablock: glTF exports one mesh with one set
        # of target names, so the snapshot must count the datablock once (no false failure).
        shared_data = SimpleNamespace(shape_keys=SimpleNamespace(key_blocks=[
            SimpleNamespace(name="Basis"), SimpleNamespace(name="Blink")]))
        a = SimpleNamespace(name="BodyA", type="MESH", data=shared_data, modifiers=[])
        b = SimpleNamespace(name="BodyB", type="MESH", data=shared_data, modifiers=[])
        old = bn.bpy
        bn.bpy = SimpleNamespace(data=SimpleNamespace(objects=[a, b], actions=[]))
        self.addCleanup(setattr, bn, "bpy", old)
        snap = bn.snapshot_export_expectations()
        self.assertEqual(snap["morph"]["meshCount"], 1)
        self.assertEqual(snap["morph"]["keyCount"], 1)
        self.assertEqual(snap["morph"]["meshes"], [{"object": "BodyA", "keys": ["Blink"]}])

    def test_snapshot_without_payload_is_all_zero(self):
        fake = SimpleNamespace(data=SimpleNamespace(
            objects=[SimpleNamespace(name="Plain", type="MESH", data=SimpleNamespace(shape_keys=None), modifiers=[])],
            actions=[]))
        old = bn.bpy
        bn.bpy = fake
        self.addCleanup(setattr, bn, "bpy", old)
        snap = bn.snapshot_export_expectations()
        self.assertEqual(snap["morph"]["meshCount"], 0)
        self.assertEqual(snap["morph"]["keyCount"], 0)
        self.assertEqual(snap["skin"], {"skinnedMeshCount": 0, "armatureCount": 0, "jointCount": 0})
        self.assertEqual(snap["animation"]["actionCount"], 0)


if __name__ == "__main__":
    unittest.main(verbosity=2)
