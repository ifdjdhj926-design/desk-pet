#!/usr/bin/env python3
"""WS6: ue_snowbreak / ue_wuwa flat textures/ copy must fail closed on basename collisions."""
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import _util  # noqa: E402

_util.ensure_compiler_paths()
from adapters import ue_snowbreak, ue_wuwa  # noqa: E402

ADAPTERS = (("ue_snowbreak", ue_snowbreak), ("ue_wuwa", ue_wuwa))


class TextureBasenameCollisionTests(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="ws6_tex_"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.raw = self.tmp / "raw"
        self.out = self.tmp / "out"
        self.raw.mkdir()

    def _put(self, rel: str, data: bytes) -> Path:
        p = self.raw / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(data)
        return p

    def test_same_basename_different_content_fails_closed_and_writes_nothing(self):
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self._put("face/tex.png", b"FACE-BYTES")
                self._put("hair/tex.png", b"HAIR-BYTES")
                with self.assertRaises(mod.TextureBasenameCollisionError) as ctx:
                    mod._copy_textures(self.raw, self.out)
                msg = str(ctx.exception)
                self.assertIn("tex.png", msg)
                self.assertIn("face/tex.png", msg)
                self.assertIn("hair/tex.png", msg)
                self.assertIn("sha256=", msg)
                self.assertFalse(self.out.exists(), "collision error must not leave partial textures/")
                # build_manifest propagates the same fail-closed error
                with self.assertRaises(mod.TextureBasenameCollisionError):
                    mod.build_manifest("cid", self.raw, self.out)
                shutil.rmtree(self.raw)
                self.raw.mkdir()

    def test_build_manifest_raises_on_collision(self):
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self._put("a/shared.png", b"AAA")
                self._put("b/shared.png", b"BBB")
                with self.assertRaises(mod.TextureBasenameCollisionError):
                    mod.build_manifest("cid", self.raw, self.out)
                self.assertFalse((self.out / "pet.manifest.json").exists())
                shutil.rmtree(self.raw)
                self.raw.mkdir()

    def test_same_basename_identical_content_collapses_to_one_file(self):
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self._put("a/tex.png", b"SAME-BYTES")
                self._put("b/tex.png", b"SAME-BYTES")
                copied = mod._copy_textures(self.raw, self.out)
                self.assertEqual(copied, ["tex.png"])
                self.assertEqual([p.name for p in self.out.iterdir()], ["tex.png"])
                self.assertEqual((self.out / "tex.png").read_bytes(), b"SAME-BYTES")
                shutil.rmtree(self.out)
                shutil.rmtree(self.raw)
                self.raw.mkdir()

    def test_unique_basenames_in_subdirs_are_all_flattened_and_copied(self):
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self._put("body/body.png", b"BODY")
                self._put("hair/hair.jpg", b"HAIR")
                self._put("nested/deep/eye.tga", b"EYE")
                copied = mod._copy_textures(self.raw, self.out)
                self.assertEqual(copied, ["body.png", "eye.tga", "hair.jpg"])
                self.assertEqual(sorted(p.name for p in self.out.iterdir()),
                                 ["body.png", "eye.tga", "hair.jpg"])
                self.assertEqual((self.out / "body.png").read_bytes(), b"BODY")
                self.assertEqual((self.out / "eye.tga").read_bytes(), b"EYE")
                shutil.rmtree(self.out)
                shutil.rmtree(self.raw)
                self.raw.mkdir()

    def test_stale_destination_content_is_replaced_not_silently_skipped(self):
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self._put("body/tex.png", b"NEW-BYTES")
                self.out.mkdir()
                (self.out / "tex.png").write_bytes(b"STALE-BYTES")
                copied = mod._copy_textures(self.raw, self.out)
                self.assertEqual(copied, ["tex.png"])
                self.assertEqual((self.out / "tex.png").read_bytes(), b"NEW-BYTES")
                shutil.rmtree(self.out)
                shutil.rmtree(self.raw)
                self.raw.mkdir()

    def test_existing_identical_destination_is_kept(self):
        self._put("tex.png", b"SAME")
        self.out.mkdir()
        (self.out / "tex.png").write_bytes(b"SAME")
        copied = ue_snowbreak._copy_textures(self.raw, self.out)
        self.assertEqual(copied, ["tex.png"])
        self.assertEqual((self.out / "tex.png").read_bytes(), b"SAME")

    def test_case_only_basename_collision_with_different_content_fails(self):
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self._put("a/Tex.png", b"UPPER")
                self._put("b/tex.png", b"lower")
                with self.assertRaises(mod.TextureBasenameCollisionError):
                    mod._copy_textures(self.raw, self.out)
                shutil.rmtree(self.raw)
                self.raw.mkdir()

    def test_single_model_file_input_is_a_noop(self):
        model = self.tmp / "model.glb"
        model.write_bytes(b"glb")
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self.assertEqual(mod._copy_textures(model, self.out), [])
                self.assertFalse(self.out.exists())

    def test_build_manifest_success_copies_unique_textures(self):
        for name, mod in ADAPTERS:
            with self.subTest(adapter=name):
                self._put("body/body.png", b"BODY")
                self._put("hair/hair.png", b"HAIR")
                manifest = mod.build_manifest("cid", self.raw, self.out)
                self.assertEqual(manifest["entry"]["texturesDir"], "textures/")
                self.assertEqual(sorted(p.name for p in (self.out / "textures").iterdir()),
                                 ["body.png", "hair.png"])
                self.assertEqual((self.out / "textures" / "body.png").read_bytes(), b"BODY")
                shutil.rmtree(self.out)
                shutil.rmtree(self.raw)
                self.raw.mkdir()


if __name__ == "__main__":
    unittest.main(verbosity=2)
