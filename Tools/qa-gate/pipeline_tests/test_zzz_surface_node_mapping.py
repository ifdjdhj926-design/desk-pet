#!/usr/bin/env python3
"""WS6: ZZZ surface->node mapping must fail closed on multi-node ambiguity (never cands[0])."""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import _util  # noqa: E402

_util.ensure_compiler_paths("zzz")
import zzz_batch_compile as zbc  # noqa: E402


def _surface(mesh_index, runtime_mesh, material="Mat"):
    return {"meshIndex": mesh_index, "runtimeMesh": runtime_mesh, "materialName": material}


def _contract(*surfaces):
    return {"surfaces": list(surfaces)}


def _gltf(*nodes):
    return {"nodes": list(nodes)}


class SurfaceNodeMappingTests(unittest.TestCase):
    def test_unique_node_maps_and_passes(self):
        contract = _contract(_surface(0, "Body"))
        gltf = _gltf({"name": "Body", "mesh": 0})
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(list(node_surfs), ["Body"])
        self.assertEqual(len(node_surfs["Body"]), 1)
        self.assertEqual(diag["ambiguousSurfaces"], [])
        self.assertEqual(diag["unresolvedSurfaces"], [])
        self.assertEqual(diag["meshNodesWithoutSurface"], [])
        self.assertEqual(diag["meshNodeCount"], 1)
        self.assertEqual(diag["mappedNodeCount"], 1)
        self.assertIsNone(zbc.assert_surface_mapping_complete("cid", diag))

    def test_multi_node_exact_runtimeMesh_match_resolves(self):
        # Two nodes reference the same mesh; exact match wins over the prefix sibling.
        gltf = _gltf({"name": "BodyCopy", "mesh": 0}, {"name": "Body", "mesh": 0}, {"name": "Aux", "mesh": 1})
        contract = _contract(_surface(0, "Body"), _surface(0, "BodyCopy"), _surface(1, "Aux"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(sorted(node_surfs), ["Aux", "Body", "BodyCopy"])
        self.assertEqual(len(node_surfs["Body"]), 1)
        self.assertEqual(len(node_surfs["BodyCopy"]), 1)
        self.assertEqual(diag["ambiguousSurfaces"], [])
        self.assertEqual(diag["meshNodesWithoutSurface"], [])
        zbc.assert_surface_mapping_complete("cid", diag)

    def test_multi_node_unique_prefix_match_resolves(self):
        gltf = _gltf({"name": "Aria_Body", "mesh": 0}, {"name": "Other", "mesh": 0})
        contract = _contract(_surface(0, "Aria_Body_01"), _surface(0, "Other"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(sorted(node_surfs), ["Aria_Body", "Other"])
        self.assertEqual(diag["ambiguousSurfaces"], [])
        zbc.assert_surface_mapping_complete("cid", diag)

    def test_multi_node_no_match_is_unresolved_and_never_falls_back_to_cands0(self):
        gltf = _gltf({"name": "Alpha", "mesh": 0}, {"name": "Beta", "mesh": 0})
        contract = _contract(_surface(0, "Gamma"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(node_surfs, {}, "ambiguous surface must not be attached to cands[0]")
        self.assertEqual(len(diag["ambiguousSurfaces"]), 1)
        amb = diag["ambiguousSurfaces"][0]
        self.assertEqual(amb["runtimeMesh"], "Gamma")
        self.assertEqual(amb["meshIndex"], 0)
        self.assertEqual(amb["candidates"], ["Alpha", "Beta"])
        self.assertEqual(amb["exactMatches"], [])
        self.assertEqual(amb["prefixMatches"], [])
        self.assertEqual(len(diag["unresolvedSurfaces"]), 1)
        self.assertEqual(diag["unresolvedSurfaces"][0]["reason"], "ambiguous_multi_node")
        self.assertEqual(diag["unmappedSurfaces"], [])
        self.assertEqual(diag["meshNodesWithoutSurface"], ["Alpha", "Beta"])
        with self.assertRaises(RuntimeError) as ctx:
            zbc.assert_surface_mapping_complete("cid", diag)
        msg = str(ctx.exception)
        self.assertIn("surface->node mapping incomplete for cid", msg)
        for token in ("Gamma", "Alpha", "Beta", "ambiguous_multi_node", "unresolved surfaces"):
            self.assertIn(token, msg)

    def test_multi_node_multiple_prefix_matches_is_ambiguous(self):
        # runtimeMesh "Body" is a prefix of BOTH candidate node names -> no unique resolution.
        gltf = _gltf({"name": "Body_1", "mesh": 0}, {"name": "Body_2", "mesh": 0})
        contract = _contract(_surface(0, "Body"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(node_surfs, {})
        amb = diag["ambiguousSurfaces"][0]
        self.assertEqual(amb["prefixMatches"], ["Body_1", "Body_2"])
        self.assertEqual(amb["exactMatches"], [])
        with self.assertRaises(RuntimeError):
            zbc.assert_surface_mapping_complete("cid", diag)

    def test_duplicate_node_names_with_same_mesh_are_ambiguous(self):
        gltf = _gltf({"name": "Body", "mesh": 0}, {"name": "Body", "mesh": 0})
        contract = _contract(_surface(0, "Body"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(node_surfs, {})
        self.assertEqual(len(diag["ambiguousSurfaces"]), 1)
        self.assertEqual(diag["ambiguousSurfaces"][0]["exactMatches"], ["Body", "Body"])
        with self.assertRaises(RuntimeError):
            zbc.assert_surface_mapping_complete("cid", diag)

    def test_empty_runtimeMesh_with_multiple_nodes_is_ambiguous(self):
        gltf = _gltf({"name": "Alpha", "mesh": 0}, {"name": "Beta", "mesh": 0})
        contract = _contract(_surface(0, ""))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(node_surfs, {})
        self.assertEqual(len(diag["ambiguousSurfaces"]), 1)

    def test_missing_mesh_index_is_unresolved_with_details(self):
        gltf = _gltf({"name": "Body", "mesh": 0})
        contract = _contract(_surface(99, "Ghost"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(node_surfs, {})
        self.assertEqual(diag["unmappedSurfaces"], ["Ghost"])
        self.assertEqual(diag["unresolvedSurfaces"][0]["reason"], "no_node_for_mesh_index")
        self.assertEqual(diag["unresolvedSurfaces"][0]["meshIndex"], 99)
        with self.assertRaises(RuntimeError) as ctx:
            zbc.assert_surface_mapping_complete("cid", diag)
        self.assertIn("Ghost", str(ctx.exception))

    def test_mesh_node_without_surface_still_fails(self):
        gltf = _gltf({"name": "Body", "mesh": 0}, {"name": "Plain", "mesh": 1})
        contract = _contract(_surface(0, "Body"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(sorted(node_surfs), ["Body"])
        self.assertEqual(diag["unresolvedSurfaces"], [])
        self.assertEqual(diag["meshNodesWithoutSurface"], ["Plain"])
        with self.assertRaises(RuntimeError) as ctx:
            zbc.assert_surface_mapping_complete("cid", diag)
        self.assertIn("Plain", str(ctx.exception))
        self.assertIn("mesh nodes without surface", str(ctx.exception))

    def test_multiple_surfaces_on_same_node_are_kept(self):
        gltf = _gltf({"name": "Body", "mesh": 0})
        contract = _contract(_surface(0, "Body", "MatA"), _surface(0, "Body", "MatB"))
        node_surfs, diag = zbc.map_surfaces_to_nodes(contract, gltf)
        self.assertEqual(len(node_surfs["Body"]), 2)
        zbc.assert_surface_mapping_complete("cid", diag)


if __name__ == "__main__":
    unittest.main(verbosity=2)
