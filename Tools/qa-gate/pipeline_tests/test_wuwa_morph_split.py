#!/usr/bin/env python3
"""WS6: WuWa morph targets must be split per material primitive (never assigned to max(cnt) only)."""
import copy
import shutil
import sys
import tempfile
import unittest
from array import array
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import _util  # noqa: E402

_util.ensure_compiler_paths("wuwa")
import wuwa_batch_compile as wbc  # noqa: E402
import wuwa_batch_audit as wba  # noqa: E402
from wuwa_glb import read_glb, read_accessor  # noqa: E402


def _make_lod():
    """5 vertices, 2 material sections sharing vertex 2, 3 morphs.

    MatA indices [0,1,2] (used {0,1,2}); MatB indices [2,3,4] (used {2,3,4}).
      Blink  : vertices [0,3] -> spans MatA + MatB
      Smile  : vertex  [1]   -> MatA only
      Shared : vertex  [2]   -> vertex shared by both sections; must reach both primitives
    """
    P = array("f", [0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0,
                     1.0, 1.0, 0.0, 2.0, 0.0, 0.0])
    N = array("f", [0.0, 0.0, 1.0] * 5)
    UV = array("f", [0.0, 0.0, 1.0, 0.0, 0.0, 1.0, 1.0, 1.0, 0.5, 0.5])
    IDX = array("I", [0, 1, 2, 2, 3, 4])
    return {
        "positions": P, "normals": N, "uvs": [UV], "indices": IDX,
        "materials": [
            {"name": "MatA", "firstIndex": 0, "numFaces": 1},
            {"name": "MatB", "firstIndex": 3, "numFaces": 1},
        ],
        "weights": [(0, v, 1.0) for v in range(5)],
        "morphs": [
            {"name": "Blink", "vertices": array("I", [0, 3]),
             "deltas": array("f", [0.1, 0.0, 0.0, 0.0, 0.1, 0.0])},
            {"name": "Smile", "vertices": array("I", [1]),
             "deltas": array("f", [0.0, 0.2, 0.0])},
            {"name": "Shared", "vertices": array("I", [2]),
             "deltas": array("f", [0.0, 0.0, 0.05])},
        ],
    }


def _make_model(lod):
    bones = [
        {"name": "Bip001Head", "parent": -1, "pos": [0.0, 0.0, 165.0], "rot": [0.0, 0.0, 0.0, 1.0], "scale": [1.0, 1.0, 1.0]},
        {"name": "Bip001Pelvis", "parent": -1, "pos": [0.0, 0.0, 90.0], "rot": [0.0, 0.0, 0.0, 1.0], "scale": [1.0, 1.0, 1.0]},
        {"name": "Bip001Spine", "parent": 1, "pos": [0.0, 0.0, 110.0], "rot": [0.0, 0.0, 0.0, 1.0], "scale": [1.0, 1.0, 1.0]},
    ]
    return {"bones": bones, "lods": [lod]}


_META = [
    {"name": "MatA", "profile": "face", "doubleSided": False},
    {"name": "MatB", "profile": "cloth", "doubleSided": False},
]


def _delta_at(values, index):
    x, y, z = values[index]
    return (round(x, 6), round(y, 6), round(z, 6))


class AssignMorphTargetsUnitTests(unittest.TestCase):
    def test_spanning_morph_is_attached_to_every_owning_section(self):
        lod = _make_lod()
        used_by_mat = [{0, 1, 2}, {2, 3, 4}]
        morph_by_mat, spans = wbc.assign_morph_targets(lod, used_by_mat)
        self.assertEqual([m["name"] for m in morph_by_mat[0]], ["Blink", "Smile", "Shared"])
        self.assertEqual([m["name"] for m in morph_by_mat[1]], ["Blink", "Shared"])
        self.assertEqual([s["name"] for s in spans], ["Blink", "Shared"])
        self.assertEqual(spans[0], {"name": "Blink",
                                    "materialCounts": {"MatA": 1, "MatB": 1},
                                    "materials": [0, 1]})
        # vertex 2 is in BOTH index ranges -> contributes to both sections (not just one owner)
        self.assertEqual(spans[1]["materialCounts"], {"MatA": 1, "MatB": 1})

    def test_single_section_morph_is_not_duplicated(self):
        lod = _make_lod()
        lod["morphs"] = [m for m in lod["morphs"] if m["name"] == "Smile"]
        morph_by_mat, spans = wbc.assign_morph_targets(lod, [{0, 1, 2}, {2, 3, 4}])
        self.assertEqual([m["name"] for m in morph_by_mat[0]], ["Smile"])
        self.assertEqual(morph_by_mat[1], [])
        self.assertEqual(spans, [])

    def test_three_sections_all_receive_the_target(self):
        lod = {
            "materials": [{"name": "A"}, {"name": "B"}, {"name": "C"}],
            "morphs": [{"name": "Wide", "vertices": array("I", [0, 1, 2]), "deltas": array("f", [0.0] * 9)}],
        }
        morph_by_mat, spans = wbc.assign_morph_targets(lod, [{0}, {1}, {2}])
        for i in range(3):
            self.assertEqual([m["name"] for m in morph_by_mat[i]], ["Wide"])
        self.assertEqual(len(spans), 1)
        self.assertEqual(spans[0]["materialCounts"], {"A": 1, "B": 1, "C": 1})
        self.assertEqual(spans[0]["materials"], [0, 1, 2])

    def test_morph_with_no_vertex_in_any_section_fails_closed(self):
        lod = {
            "materials": [{"name": "A"}],
            "morphs": [{"name": "Ghost", "vertices": array("I", [99]), "deltas": array("f", [0.0, 0.0, 0.0])}],
        }
        with self.assertRaises(RuntimeError) as ctx:
            wbc.assign_morph_targets(lod, [{0, 1, 2}])
        self.assertIn("Ghost", str(ctx.exception))
        self.assertIn("material section", str(ctx.exception))


class BuildModelGlbMorphSplitTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="ws6_wuwa_"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self._orig_helper = wbc.compute_face_camera_helper
        wbc.compute_face_camera_helper = lambda *a, **k: None
        self.addCleanup(setattr, wbc, "compute_face_camera_helper", self._orig_helper)

    def _build(self):
        self.lod = _make_lod()
        self.model = _make_model(self.lod)
        self.log = []
        out = self.tmp / "model.glb"
        stats = wbc.build_model_glb(self.model, out, self.log, None, _META, "t")
        gj, gb = read_glb(out)
        return out, stats, gj, gb

    def test_glb_contains_split_targets_with_local_deltas(self):
        out, stats, gj, gb = self._build()
        self.assertEqual(stats["sourceMorphs"], 3)
        self.assertEqual(stats["morphTargets"], 5)  # 3 on MatA + 2 on MatB (2 spanning morphs duplicated)
        self.assertEqual(len(stats["splitMorphs"]), 2)
        self.assertEqual([s["material"] for s in stats["primitives"]], ["MatA", "MatB"])
        self.assertEqual([s["morphTargets"] for s in stats["primitives"]], [3, 2])
        self.assertEqual(len(gj["meshes"]), 2)

        mesh_a, mesh_b = gj["meshes"]
        self.assertEqual(mesh_a["extras"]["targetNames"], ["Blink", "Smile", "Shared"])
        self.assertEqual(mesh_b["extras"]["targetNames"], ["Blink", "Shared"])
        pa, pb = mesh_a["primitives"][0], mesh_b["primitives"][0]
        self.assertEqual(len(pa["targets"]), 3)
        self.assertEqual(len(pb["targets"]), 2)

        # MatA local vertex order: global [0,1,2]; MatB local order: global [2,3,4].
        a_blink = read_accessor(gj, gb, pa["targets"][0]["POSITION"])
        b_blink = read_accessor(gj, gb, pb["targets"][0]["POSITION"])
        self.assertEqual(_delta_at(a_blink, 0), (0.001, 0.0, 0.0))   # global v0 (Blink delta x=0.1)
        self.assertEqual(_delta_at(a_blink, 1), (0.0, 0.0, 0.0))
        self.assertEqual(_delta_at(a_blink, 2), (0.0, 0.0, 0.0))
        self.assertEqual(_delta_at(b_blink, 0), (0.0, 0.0, 0.0))
        self.assertEqual(_delta_at(b_blink, 1), (0.0, 0.0, -0.001))  # global v3 (Blink delta y=0.1)
        self.assertEqual(_delta_at(b_blink, 2), (0.5 * 0, 0.0, 0.0))

        a_smile = read_accessor(gj, gb, pa["targets"][1]["POSITION"])
        self.assertEqual(_delta_at(a_smile, 1), (0.0, 0.0, -0.002))  # global v1, delta y=0.2
        a_shared = read_accessor(gj, gb, pa["targets"][2]["POSITION"])
        b_shared = read_accessor(gj, gb, pb["targets"][1]["POSITION"])
        # Shared vertex (global v2) reaches BOTH primitives at their local positions: 2 in A, 0 in B.
        self.assertEqual(_delta_at(a_shared, 2), (0.0, 0.0005, 0.0))
        self.assertEqual(_delta_at(b_shared, 0), (0.0, 0.0005, 0.0))
        self.assertTrue(any("split per primitive" in line for line in self.log))

    def test_compiler_output_passes_new_audit_contract(self):
        out, stats, gj, gb = self._build()
        lod = self.lod
        src_sub = [{"index": i, "material": m["name"], "firstIndex": m["firstIndex"],
                    "numFaces": m["numFaces"], "triangles": m["numFaces"], "vertexCount": 3}
                   for i, m in enumerate(lod["materials"])]
        pair = {i: {"mesh": gj["meshes"][i], "prim": gj["meshes"][i]["primitives"][0]} for i in range(2)}
        audit = wba.audit_morph_targets(lod, gj, src_sub, pair)
        self.assertEqual(audit["failures"], [])
        self.assertEqual(audit["checks"], {
            "morphTargetsComplete": True, "morphTargetOwnershipMatch": True,
            "morphTargetsPerPrimitiveCoherent": True, "morphNameUnionExact": True})
        self.assertEqual(audit["expectedMorphOccurrences"], 5)
        self.assertEqual(len(audit["glbAllMorphs"]), 5)
        self.assertEqual(audit["glbUniqueMorphs"], ["Blink", "Shared", "Smile"])
        self.assertEqual(audit["sourceMorphOwnership"], {
            "Blink": ["MatA", "MatB"], "Smile": ["MatA"], "Shared": ["MatA", "MatB"]})
        self.assertEqual(audit["glbMorphsBySubmesh"][0]["primitiveTargetCounts"], [3])
        self.assertEqual(audit["glbMorphsBySubmesh"][1]["primitiveTargetCounts"], [2])

    def _audit(self, gj, gb=None, lod=None):
        lod = lod or self.lod
        src_sub = [{"index": i, "material": m["name"], "firstIndex": m["firstIndex"],
                    "numFaces": m["numFaces"], "triangles": m["numFaces"], "vertexCount": 3}
                   for i, m in enumerate(lod["materials"])]
        pair = {i: {"mesh": gj["meshes"][i], "prim": gj["meshes"][i]["primitives"][0]} for i in range(2)}
        return wba.audit_morph_targets(lod, gj, src_sub, pair)

    def test_audit_rejects_old_max_owner_style_output(self):
        # Simulate the pre-v22.7 compiler: Blink/Smile -> MatA only, Shared -> MatB only
        # (owner[v] = last section containing v), i.e. each morph lost on one owning section.
        out, stats, gj, gb = self._build()
        old = copy.deepcopy(gj)
        mesh_a, mesh_b = old["meshes"]
        a_names = mesh_a["extras"]["targetNames"]
        a_i = a_names.index("Shared")
        a_names.pop(a_i)
        mesh_a["primitives"][0]["targets"].pop(a_i)
        b_names = mesh_b["extras"]["targetNames"]
        b_i = b_names.index("Blink")
        b_names.pop(b_i)
        mesh_b["primitives"][0]["targets"].pop(b_i)
        audit = self._audit(old)
        self.assertFalse(audit["checks"]["morphTargetsComplete"])
        self.assertFalse(audit["checks"]["morphTargetOwnershipMatch"])
        self.assertTrue(audit["checks"]["morphTargetsPerPrimitiveCoherent"])
        # unique name union is still exact (all 3 names exist somewhere), but occurrence counts are not
        self.assertTrue(audit["checks"]["morphNameUnionExact"])
        self.assertTrue(any("Blink" in f and "MatB" in f for f in audit["failures"]), audit["failures"])
        self.assertTrue(any("Shared" in f and "MatA" in f for f in audit["failures"]), audit["failures"])
        self.assertEqual(audit["expectedMorphOccurrences"], 5)
        self.assertEqual(len(audit["glbAllMorphs"]), 3)

    def test_audit_rejects_wrong_owner_even_when_global_names_match(self):
        out, stats, gj, gb = self._build()
        bad = copy.deepcopy(gj)
        mesh_a, mesh_b = bad["meshes"]
        # Move "Smile" from MatA (correct) to MatB (non-owning): global multiset stays identical.
        idx = mesh_a["extras"]["targetNames"].index("Smile")
        mesh_a["extras"]["targetNames"].pop(idx)
        moved = mesh_a["primitives"][0]["targets"].pop(idx)
        mesh_b["extras"]["targetNames"].append("Smile")
        mesh_b["primitives"][0]["targets"].append(moved)
        audit = self._audit(bad)
        self.assertTrue(audit["checks"]["morphTargetsComplete"])
        self.assertTrue(audit["checks"]["morphNameUnionExact"])
        self.assertFalse(audit["checks"]["morphTargetOwnershipMatch"])
        self.assertTrue(any("MatB" in f and "Smile" in f for f in audit["failures"]), audit["failures"])

    def test_audit_rejects_incoherent_per_primitive_target_counts(self):
        out, stats, gj, gb = self._build()
        bad = copy.deepcopy(gj)
        prims = bad["meshes"][0]["primitives"]
        extra_prim = copy.deepcopy(prims[0])
        extra_prim["targets"] = extra_prim["targets"][:1]
        prims.append(extra_prim)
        audit = self._audit(bad)
        self.assertFalse(audit["checks"]["morphTargetsPerPrimitiveCoherent"])
        self.assertTrue(any("per-primitive target counts" in f for f in audit["failures"]), audit["failures"])
        self.assertTrue(audit["checks"]["morphTargetsComplete"])

    def test_audit_rejects_renamed_target(self):
        out, stats, gj, gb = self._build()
        bad = copy.deepcopy(gj)
        bad["meshes"][0]["extras"]["targetNames"][1] = "Grin"
        audit = self._audit(bad)
        self.assertFalse(audit["checks"]["morphTargetsComplete"])
        self.assertFalse(audit["checks"]["morphTargetOwnershipMatch"])
        self.assertFalse(audit["checks"]["morphNameUnionExact"])
        self.assertTrue(any("Grin" in f for f in audit["failures"]), audit["failures"])

    def test_audit_rejects_missing_targetNames_even_if_targets_exist(self):
        out, stats, gj, gb = self._build()
        bad = copy.deepcopy(gj)
        bad["meshes"][1].pop("extras")
        audit = self._audit(bad)
        self.assertFalse(audit["checks"]["morphTargetsPerPrimitiveCoherent"])
        self.assertFalse(audit["checks"]["morphTargetsComplete"])
        self.assertTrue(any("extras.targetNames" in f for f in audit["failures"]), audit["failures"])

    def test_audit_rejects_orphan_source_morph(self):
        out, stats, gj, gb = self._build()
        lod = copy.deepcopy(self.lod)
        lod["morphs"].append({"name": "Ghost", "vertices": array("I", [99]),
                              "deltas": array("f", [0.0, 0.0, 0.0])})
        audit = self._audit(gj, lod=lod)
        self.assertFalse(audit["checks"]["morphTargetsComplete"])
        self.assertFalse(audit["checks"]["morphNameUnionExact"])
        self.assertEqual(audit["orphanSourceMorphs"], ["Ghost"])
        self.assertTrue(any("Ghost" in f for f in audit["failures"]), audit["failures"])

    def test_audit_fails_when_section_has_no_paired_glb_mesh(self):
        out, stats, gj, gb = self._build()
        audit = self._audit(gj, lod=self.lod)
        src_sub = [{"index": 0, "material": "MatA"}, {"index": 1, "material": "MatB"}]
        pair = {0: {"mesh": gj["meshes"][0], "prim": gj["meshes"][0]["primitives"][0]}}
        broken = wba.audit_morph_targets(self.lod, gj, src_sub, pair)
        self.assertFalse(broken["checks"]["morphTargetsComplete"])
        self.assertFalse(broken["checks"]["morphTargetOwnershipMatch"])
        self.assertFalse(broken["checks"]["morphTargetsPerPrimitiveCoherent"])
        self.assertTrue(any("no GLB mesh paired" in f for f in broken["failures"]), broken["failures"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
