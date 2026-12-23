#!/usr/bin/env python3
"""Run the WS6 pipeline unit tests.

Usage (from the DeskPetUnity repo root):
  C:/Python314/python.exe Tools/qa-gate/pipeline_tests/run_pipeline_tests.py
  C:/Python314/python.exe -m unittest discover -s Tools/qa-gate/pipeline_tests -p "test_*.py" -v
"""
import sys
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent


def main() -> int:
    if str(HERE) not in sys.path:
        sys.path.insert(0, str(HERE))
    suite = unittest.defaultTestLoader.discover(str(HERE), pattern="test_*.py", top_level_dir=str(HERE))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    return 0 if result.wasSuccessful() else 1


if __name__ == "__main__":
    raise SystemExit(main())
