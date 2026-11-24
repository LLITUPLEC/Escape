"""Bounded ELF note parsing and APK-to-symbol identity regression checks."""
import importlib.util
from contextlib import redirect_stdout
import io
import json
from pathlib import Path
import struct
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch
from zipfile import ZipFile

SPEC = importlib.util.spec_from_file_location("android_symbols", Path(__file__).with_name("package_android_symbols.py"))
SYMBOLS = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(SYMBOLS)


def elf(bits=64, order="<", build_id=b"\x12" * 20, extra_note=b"", symbols=False):
    ident = b"\x7fELF" + bytes([2 if bits == 64 else 1, 1 if order == "<" else 2, 1]) + b"\0" * 9
    header_format = order + ("16sHHIQQQIHHHHHH" if bits == 64 else "16sHHIIIIIHHHHHH")
    ph_format = order + ("IIQQQQQQ" if bits == 64 else "IIIIIIII")
    hs, ps = struct.calcsize(header_format), struct.calcsize(ph_format)
    note = struct.pack(order + "III", 4, len(build_id), 3) + b"GNU\0" + build_id + extra_note
    sections = b""
    shoff, shsize, shcount, shstrings = (0, 0, 0, 0)
    if symbols:
        names = b"\0.shstrtab\0.symtab\0.debug_info\0"
        sh_format = order + ("IIQQQQIIQQ" if bits == 64 else "IIIIIIIIII")
        shoff, shsize, shcount, shstrings = (hs + ps + len(note), struct.calcsize(sh_format), 4, 1)
        pack_section = lambda *fields: struct.pack(sh_format, *fields)
        data_offset = shoff + shsize * shcount
        sections = (bytes(shsize) + pack_section(1, 3, 0, 0, data_offset, len(names), 0, 0, 1, 0)
                    + pack_section(11, 2, 0, 0, data_offset + len(names), 1, 0, 0, 1, 1)
                    + pack_section(19, 1, 0, 0, data_offset + len(names) + 1, 1, 0, 0, 1, 0)
                    + names + b"\0\0")
    header = struct.pack(header_format, ident, 3, 183 if bits == 64 else 40, 1, 0, hs, shoff, 0, hs, ps, 1, shsize, shcount, shstrings)
    ph = struct.pack(ph_format, 4, 0, hs + ps, 0, 0, len(note), len(note), 4) if bits == 64 else struct.pack(ph_format, 4, hs + ps, 0, 0, len(note), len(note), 0, 4)
    return header + ph + note + sections


class SymbolIdentityTests(unittest.TestCase):
    def test_both_android_abis_and_both_endian_notes(self):
        for bits, abi in ((32, "armeabi-v7a"), (64, "arm64-v8a")):
            for order in ("<", ">"):
                with self.subTest(bits=bits, order=order):
                    metadata = SYMBOLS.elf_metadata(io.BytesIO(elf(bits, order)))
                    self.assertEqual(metadata["buildId"], "12" * 20)
                    self.assertEqual(metadata["elfBits"], bits)
                    self.assertTrue(SYMBOLS.same_build(metadata, metadata, abi))

    def test_a_reused_filename_cannot_substitute_another_compilation_or_abi(self):
        source = SYMBOLS.elf_metadata(io.BytesIO(elf()))
        other = SYMBOLS.elf_metadata(io.BytesIO(elf(build_id=b"\x34" * 20)))
        self.assertFalse(SYMBOLS.same_build(source, other, "arm64-v8a"))
        self.assertFalse(SYMBOLS.same_build(source, source, "armeabi-v7a"))

    def test_conflicting_gnu_build_ids_are_not_arbitrarily_selected(self):
        second = struct.pack("<III", 4, 20, 3) + b"GNU\0" + b"\x56" * 20
        with self.assertRaisesRegex(ValueError, "unambiguous"):
            SYMBOLS.elf_metadata(io.BytesIO(elf(extra_note=second)))

    def test_truncated_note_is_rejected(self):
        data = bytearray(elf())
        struct.pack_into("<I", data, 120 + 4, 1000)
        with self.assertRaisesRegex(ValueError, "Truncated ELF note"):
            SYMBOLS.elf_metadata(io.BytesIO(data))

    def test_out_of_file_note_and_non_elf_are_rejected(self):
        with self.assertRaisesRegex(ValueError, "outside"):
            SYMBOLS.elf_metadata(io.BytesIO(elf()[:-1]))
        with self.assertRaisesRegex(ValueError, "Expected ELF"):
            SYMBOLS.elf_metadata(io.BytesIO(b"invalid-file-with-more-than-sixteen-bytes"))


class ReleaseCloneCleanupTests(unittest.TestCase):
    def setUp(self):
        fixture = TemporaryDirectory()
        self.addCleanup(fixture.cleanup)
        self.root = Path(fixture.name).resolve()
        self.version = "9.8.7"
        root_patch = patch.object(SYMBOLS, "ROOT", self.root)
        root_patch.start()
        self.addCleanup(root_patch.stop)
        self.clone = self.root / ".cache/release-work" / self.version / "editor"
        self.library = self.clone / "Library"
        self.build_root = self.clone / SYMBOLS.IL2CPP_BUILD
        apk_name = f"Escape-Expedition-{self.version}-20261114-120000.apk"
        self.apk = self.root / "Builds" / self.version / apk_name
        self.apk.parent.mkdir(parents=True)
        with ZipFile(self.apk, "w") as archive:
            for bits, abi in ((32, "armeabi-v7a"), (64, "arm64-v8a")):
                archive.writestr(f"lib/{abi}/libil2cpp.so", elf(bits))
                symbols = self.build_root / abi
                symbols.mkdir(parents=True)
                (symbols / "libil2cpp.so").write_bytes(elf(bits))
                for kind in ("sym", "dbg"):
                    (symbols / f"libil2cpp.{kind}.so").write_bytes(elf(bits, symbols=True))
        self.archive = self.apk.with_suffix(".symbols.zip")
        self.validation = self.root / "validation/apk-validation.json"
        self.validation.parent.mkdir()
        self.validation.write_text(json.dumps({
            "build_result": "Succeeded", "signature_verified": True, "development_build": False, "debuggable": False,
            "version": self.version, "version_code": 123, "apk": apk_name, "bytes": self.apk.stat().st_size,
            "sha256": SYMBOLS.sha256(self.apk), "native_abis": list(SYMBOLS.ABI_MACHINE),
        }), encoding="utf-8")
        self.report = self.validation.with_name("symbols-validation.json")
        self.native_report = self.library / "LastBuild.buildreport"
        self.native_report.write_bytes(b"native build report")
        self.clone_apk = self.clone / "Builds" / self.version / apk_name
        self.clone_apk.parent.mkdir(parents=True)
        self.clone_apk.write_bytes(self.apk.read_bytes())
        self.status = self.clone_apk.with_name("build-status.json")
        self.status.write_text(json.dumps({
            "state": "succeeded", "result": "Succeeded", "development": False, "output": str(self.clone_apk)
        }), encoding="utf-8")
        self.source = self.clone / "Assets/asset.txt"
        self.source.parent.mkdir()
        self.source.write_text("asset", encoding="utf-8")
        self.root_cache = self.root / "Library"
        self.root_cache.mkdir()

    def package(self, *flags):
        args = ["package_android_symbols.py", "--apk-validation", str(self.validation),
                "--il2cpp-build-root", str(self.build_root), "--engine-symbols-root", str(self.root / "engine"), *flags]
        with patch.object(sys, "argv", args), redirect_stdout(io.StringIO()):
            SYMBOLS.main()

    def test_success_removes_only_the_clone_library_and_can_be_verified_again(self):
        self.package()
        self.assertFalse(self.library.exists())
        self.assertTrue(self.archive.is_file())
        self.assertEqual(self.apk.read_bytes(), self.clone_apk.read_bytes())
        self.assertTrue(self.status.is_file())
        self.assertTrue(self.source.is_file())
        self.assertTrue(self.root_cache.is_dir())
        self.assertEqual((self.clone / "Logs" / (self.apk.stem + ".buildreport")).read_bytes(), b"native build report")
        report = json.loads(self.report.read_text(encoding="utf-8"))
        self.assertTrue(report["sourceInputsDeleted"])
        self.package()
        self.assertEqual(report, json.loads(self.report.read_text(encoding="utf-8")))

    def test_packaging_failure_keeps_the_compiled_inputs(self):
        (self.build_root / "arm64-v8a/libil2cpp.dbg.so").write_bytes(elf(build_id=b"x" * 20, symbols=True))
        with self.assertRaisesRegex(ValueError, "symbols do not match APK"):
            self.package()
        self.assertTrue(self.native_report.is_file())
        self.assertFalse(self.archive.exists())

    def test_active_editor_or_explicit_keep_prevents_cleanup(self):
        lock = self.clone / "Temp/UnityLockfile"
        lock.parent.mkdir()
        lock.touch()
        with patch.object(sys, "stderr", io.StringIO()) as errors:
            self.package()
        self.assertIn("release clone open", errors.getvalue())
        self.assertTrue(self.native_report.is_file())
        lock.unlink()
        self.package("--keep-unity-cache")
        self.assertTrue(self.native_report.is_file())
        self.package()
        self.assertFalse(self.library.exists())

    def test_interrupted_removal_retries_using_the_verified_archive(self):
        with patch.object(SYMBOLS.shutil, "rmtree", side_effect=PermissionError("busy")), patch.object(sys, "stderr", io.StringIO()):
            self.package()
        self.assertFalse(self.library.exists())
        retired = self.clone / ("Library.cleanup-" + self.apk.stem)
        self.assertTrue(retired.exists())
        with self.archive.open("ab") as file:
            file.write(b"changed")
        with self.assertRaisesRegex(ValueError, "Existing symbols validation differs"):
            self.package()
        self.assertTrue(retired.exists())
        with self.archive.open("r+b") as file:
            file.truncate(self.archive.stat().st_size - len(b"changed"))
        self.package()
        self.assertFalse(retired.exists())

    def test_cleanup_refuses_link_or_junction_inside_library(self):
        (self.library / "linked").mkdir()
        # Creating junctions needs permissions on some test runners.
        reparse = SYMBOLS.is_reparse_point
        with patch.object(SYMBOLS, "is_reparse_point", side_effect=lambda path: path.name == "linked" or reparse(path)), \
             patch.object(sys, "stderr", io.StringIO()) as errors:
            self.package()
        self.assertIn("Unexpected link or junction", errors.getvalue())
        self.assertTrue(self.native_report.is_file())
        self.assertTrue(self.root_cache.is_dir())


if __name__ == "__main__":
    unittest.main()
