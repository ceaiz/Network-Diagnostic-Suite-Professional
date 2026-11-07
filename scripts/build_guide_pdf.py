#!/usr/bin/env python3
"""Build the Persian user guide PDF from docs/guide/guide-fa.html.

Runs identically on a developer machine and in GitHub Actions:
    python scripts/build_guide_pdf.py            # -> dist/NetworkDiagnosticSuite-Guide-FA.pdf
    python scripts/build_guide_pdf.py -o out.pdf # custom output path

Requires: pip install weasyprint  (Ubuntu/Actions: apt-get install -y libpango-1.0-0 libpangocairo-1.0-0)
"""
from __future__ import annotations

import argparse
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
GUIDE_HTML = ROOT / "docs" / "guide" / "guide-fa.html"
DEFAULT_OUT = ROOT / "dist" / "NetworkDiagnosticSuite-Guide-FA.pdf"


def detect_version(html: str) -> str:
    match = re.search(r"نسخه (\d+\.\d+\.\d+)", html)
    return match.group(1) if match else "1.2.0"


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("-o", "--output", type=pathlib.Path, default=DEFAULT_OUT,
                        help="output PDF path (default: dist/NetworkDiagnosticSuite-Guide-FA.pdf)")
    args = parser.parse_args()

    if not GUIDE_HTML.exists():
        print(f"Guide source not found: {GUIDE_HTML}", file=sys.stderr)
        return 1

    # Import lazily so argparse --help works even without the dependency.
    from weasyprint import HTML

    html = GUIDE_HTML.read_text(encoding="utf-8")
    version = detect_version(html)
    args.output.parent.mkdir(parents=True, exist_ok=True)

    HTML(filename=str(GUIDE_HTML), base_url=str(GUIDE_HTML.parent)).write_pdf(str(args.output))

    size_kb = args.output.stat().st_size / 1024
    print(f"OK: {args.output} ({size_kb:.0f} KB) — guide version {version}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
