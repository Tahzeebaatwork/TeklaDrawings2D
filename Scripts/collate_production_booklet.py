"""Bind shop sheets into an engineer fabrication booklet PDF (3-6 pages by role).

Sheet numbers follow the per-piece booklet plan (booklet_plans.json, written by the
Tekla run next to the PDF folder):
  3 pages: 1 Hardware, 2 Placing (+ A-A + plan), 3 BBS            (W10-78)
  4 pages: 1 Hardware, 2 Placing, 3 Sections, 4 BBS               (W10-26)
  5 pages: 1 Hardware, 2 Hardware details, 3 Placing, 4 Sections, 5 BBS  (W10-47)
The highest-numbered (or BBS/TABLE-named) sheet is always last.
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

try:
    import fitz  # PyMuPDF
except ImportError:
    print("PyMuPDF required: pip install pymupdf", file=sys.stderr)
    sys.exit(2)

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_PDF_DIR = ROOT / "Export" / "CivilDrawings" / "new with macros" / "PDF"


def first_existing(*paths):
    for p in paths:
        if p is not None and Path(p).exists():
            return Path(p)
    return None


def sheet_paths(pdf_dir: Path, mark: str):
    import re
    pdf_dir = Path(pdf_dir)

    # Collect all drawing sheet PDFs for this piece mark (exclude booklet outputs)
    files = [
        f for f in pdf_dir.glob(f"{mark}*.pdf")
        if not f.name.startswith("P22-132.") and not f.name.endswith(".GENERATED.pdf")
    ]
    if not files:
        return []

    # Find maximum suffix number for this mark
    nums = []
    for f in files:
        m = re.search(r"_-_(\d+)", f.stem)
        if m:
            nums.append(int(m.group(1)))
    max_num = max(nums) if nums else 4

    def get_role_rank(path: Path):
        name = path.stem.upper()
        # 1. Page 1: Always Hardware
        if "_-_1" in name or name.endswith("_1") or name == mark.upper():
            return (1, 1)
        # 2. Last Page: Always BBS Table
        if "BBS" in name or "TABLE" in name:
            return (999, 999)
        m = re.search(r"_-_(\d+)", name)
        if m:
            num = int(m.group(1))
            if num == 1:
                return (1, 1)
            if num == max_num:  # The highest numbered sheet created by macros is BBS Table
                return (999, num)
            return (2, num)  # Middle pages (2, 3, 4...): Placing, Sections, Details
        if "PLACING" in name:
            return (2, 2)
        if "SECTION" in name:
            return (2, 3)
        return (2, 50)

    # Deduplicate (prefer clean numbered stems like _-_2.pdf over _-_2_Placing.pdf if both exist)
    unique_sheets = []
    seen_stems = set()
    for f in sorted(files, key=get_role_rank):
        # Extract base sheet tag e.g. _-_2
        m = re.search(r"_-_(\d+)", f.stem)
        tag = m.group(0) if m else f.stem
        if tag not in seen_stems:
            seen_stems.add(tag)
            unique_sheets.append(f)

    return unique_sheets


def expected_pages(pdf_dir: Path, mark: str):
    """Page count from booklet_plans.json beside the PDF folder, or None."""
    import json
    for cand in (Path(pdf_dir) / "booklet_plans.json", Path(pdf_dir).parent / "booklet_plans.json"):
        if cand.exists():
            try:
                plans = json.loads(cand.read_text(encoding="utf-8"))
            except (OSError, ValueError):
                return None
            for key, plan in plans.items():
                if key.upper() == mark.upper():
                    return plan.get("pageCount"), plan.get("pages")
    return None


def main():
    parser = argparse.ArgumentParser(description="Collate CU role sheets into one booklet PDF")
    parser.add_argument("--mark", default="W10-175")
    parser.add_argument("--pdf-dir", default=None, help="Folder with W10-175_-_1.pdf etc.")
    parser.add_argument("--out", default=None, help="Output booklet path")
    args = parser.parse_args()

    pdf_dir = Path(args.pdf_dir) if args.pdf_dir else DEFAULT_PDF_DIR
    pages = sheet_paths(pdf_dir, args.mark)
    if not pages:
        print(f"No sheet PDFs found in {pdf_dir} for mark={args.mark}")
        return 1

    expected = expected_pages(pdf_dir, args.mark)
    if expected and expected[0] and expected[0] != len(pages):
        print(f"WARNING: plan for {args.mark} expects {expected[0]} pages {expected[1]}, found {len(pages)} sheet PDFs")

    out = Path(args.out) if args.out else pdf_dir / f"P22-132.{args.mark}.Rev 2.GENERATED.pdf"
    book = fitz.open()
    for idx, path in enumerate(pages):
        src = fitz.open(path)
        page_num = idx + 1
        for p in src:
            # Stamp PAGE - N in title-block corner (11x17 landscape coords from Paisley sheets)
            rect = fitz.Rect(1140, 780, 1185, 793)
            p.add_redact_annot(rect, fill=(1, 1, 1))
            p.apply_redactions()
            p.insert_text(fitz.Point(1141.6, 789.8), f"PAGE - {page_num}", fontsize=8.8, fontname="helv")
        book.insert_pdf(src)
        src.close()
        print(f"Added {path.name} as PAGE - {page_num}")
    book.save(out)
    book.close()
    print(f"Wrote {out} ({len(pages)} pages)")
    return 0 if len(pages) >= 3 else 1


if __name__ == "__main__":
    sys.exit(main())
