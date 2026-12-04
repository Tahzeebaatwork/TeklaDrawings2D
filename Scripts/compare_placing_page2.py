"""Compare a generated Page 2 placing PDF for engineer-level clarity.

Uses vector PDF text (PyMuPDF), not raster OCR.

Modes:
  - Generic (every piece): TOP IN FORM + scale, GENERAL NOTES, outer face names,
    valid N@S math, no layout junk on the elevation.
  - Strict W10-26 (--piece W10-26 or --strict-w10-26): also require the W10-26
    Rev 2 edge marks, callouts, N@S list, and full face counts.
  - With --engineer PDF: mark-set / N@S presence diff against that piece's Rev 2
    (not against W10-26 lists).

Writes placing_page2_scorecard_<piece>.txt next to the candidate PDF (or --out).

  python Scripts/compare_placing_page2.py --piece W10-26 \\
      --candidate Export/.../W10-26_-_2.pdf \\
      --engineer path/to/P22-132.W10-26.Rev_2.pdf
"""
from __future__ import annotations

import argparse
import datetime as dt
import re
import sys
from pathlib import Path

try:
    import pymupdf as fitz
except ImportError:
    print("PyMuPDF required: pip install pymupdf", file=sys.stderr)
    sys.exit(2)

ROOT = Path(__file__).resolve().parents[1]
DRAWING_X = 0.78

# Engineer Page 2 (W10-26) ground truth — only used in strict W10-26 mode.
REQUIRED_EDGE_MARKS = {
    "RB10M 0100": 11,
    "RB10M 0132": 12,
    "RB10M 0105": 2,
    "RB10M 0152": 2,
    "RB10M 0130": 6,
    "RB10M 0127": 16,
    "RB10M 0151": 7,
}

REQUIRED_CALLOUT_TOKENS = [
    "RB10M 0061",
    "RB10M 0149",
    "RB10M 0051",
    "10M - 600",
    "10M - 340",
    "RB25M 0146",
]

REQUIRED_NAS = [
    "8@203=1624",
    "4@203=812",
    "3@250=750",
    "4@250=1000",
    "6@235=1410",
    "4@390=1560",
    "2@250=500",
]

# Layout junk that should never appear on a mesh Page 2 elevation (all walls).
FORBIDDEN_LAYOUT_TOKENS = [
    "OVERALL",
    "HARDWARE",
    "LIFTERS",
    "GROUT",
]

# W10-26-specific two-tier leftovers (strict mode only).
FORBIDDEN_W10_26_ELEV_TOKENS = [
    "15M - 2880",
    "15M - 6410",
    "15M - 4720",
    "10M - 6410",
    "10M - 4300",
]

FACE_COUNTS_W10_26 = {
    "SIDE A": 1,
    "SIDE B": 1,
    "SIDE C": 2,
    "SIDE D": 2,
    "END 1": 1,
    "END 2": 1,
    "END 3": 1,
    "END 4": 1,
    "END 5": 1,
}

# Outer faces required on every wall's Page 2.
FACE_COUNTS_GENERIC = {
    "SIDE A": 1,
    "SIDE B": 1,
    "END 1": 1,
    "END 2": 1,
}

NAS_RE = re.compile(r"(\d+)\s*@\s*(\d+)\s*=\s*(\d+(?:[ \u00a0]\d{3})*)", re.IGNORECASE)
MARK_RE = re.compile(r"RB\d+M\s*\d{4}", re.IGNORECASE)
SPACE_NUM_RE = re.compile(r"(?<=\d) (?=\d{3}\b)")
SCALE_RE = re.compile(r"1\s*:\s*(\d+)", re.IGNORECASE)


def squash(text: str) -> str:
    return re.sub(r"\s+", "", (text or "").upper())


def normalize_nas(text: str) -> str:
    return squash(text)


def page_blob(page) -> str:
    return page.get_text("text") or ""


def drawing_blob(page) -> str:
    """Left of BOM/title column."""
    limit = page.rect.width * DRAWING_X
    parts = []
    for block in page.get_text("dict").get("blocks", []):
        for line in block.get("lines", []):
            bbox = line.get("bbox") or (0, 0, 0, 0)
            if bbox[0] > limit:
                continue
            text = "".join(span.get("text") or "" for span in line.get("spans", [])).strip()
            if text:
                parts.append(text)
    return "\n".join(parts)


def find_placing_page(doc):
    best = None
    for i, page in enumerate(doc):
        text = (page.get_text() or "").upper()
        if "TOP IN FORM" not in text:
            continue
        if "REINFORCING BILL" in text and "PAGE - 2" not in text and "PAGE-2" not in text:
            continue
        score = text.count("RB10M") + text.count("10M") + (50 if "PAGE - 2" in text or "PAGE-2" in text else 0)
        if SCALE_RE.search(text):
            score += 20
        if best is None or score > best[0]:
            best = (score, i, page)
    return None if best is None else (best[1], best[2])


def has_token(blob: str, token: str) -> bool:
    return squash(token) in squash(blob)


def count_label(blob: str, label: str) -> int:
    pat = re.compile(r"(?<![A-Z0-9])" + re.escape(label) + r"(?![A-Z0-9])", re.IGNORECASE)
    return len(pat.findall(blob or ""))


def extract_nas(blob: str) -> list[tuple[str, int, int, int]]:
    out = []
    for m in NAS_RE.finditer(blob or ""):
        n = int(m.group(1))
        s = int(m.group(2))
        total = int(SPACE_NUM_RE.sub("", m.group(3)))
        key = f"{n}@{s}={total}"
        out.append((key, n, s, total))
    return out


def qty_near_mark(blob: str, mark: str, want: int) -> bool:
    if not has_token(blob, mark):
        return False
    patterns = [
        rf"x\s*,\s*{want}\s*x",
        rf"x\s*{want}\s*x",
        rf"\bx\s*{want}\b",
        rf"\b{want}\s*x\b",
    ]
    upper = blob.upper()
    for pat in patterns:
        if re.search(pat, upper, re.IGNORECASE):
            return True
    return False


def is_strict_w10_26(piece: str, strict_flag: bool) -> bool:
    if strict_flag:
        return True
    return (piece or "").strip().upper() in {"W10-26", "W10_26", "W1026"}


def score_candidate(
    cand_path: Path,
    eng_path: Path | None,
    piece: str,
    *,
    strict_w10_26: bool = False,
) -> tuple[list[str], int, int]:
    lines: list[str] = []
    fails = 0
    passes = 0
    strict = is_strict_w10_26(piece, strict_w10_26)

    def ok(msg: str):
        nonlocal passes
        passes += 1
        lines.append("PASS  " + msg)

    def bad(msg: str):
        nonlocal fails
        fails += 1
        lines.append("FAIL  " + msg)

    def info(msg: str):
        lines.append("INFO  " + msg)

    doc = fitz.open(cand_path)
    chosen = find_placing_page(doc)
    if chosen is None:
        bad("placing page (TOP IN FORM) not found in candidate")
        doc.close()
        return lines, passes, fails
    idx, page = chosen
    full = page_blob(page)
    elev = drawing_blob(page)
    info(f"candidate page index={idx + 1} size={page.rect.width:.0f}x{page.rect.height:.0f}")
    info(f"mode={'strict-W10-26' if strict else 'generic-clarity'}")

    eng_full = ""
    if eng_path and eng_path.exists():
        edoc = fitz.open(eng_path)
        echosen = find_placing_page(edoc)
        if echosen is not None:
            eng_full = page_blob(echosen[1])
            info(f"engineer placing page index={echosen[0] + 1}")
        else:
            info("engineer placing page not found")
        edoc.close()
    else:
        info("no engineer PDF provided")

    # --- generic clarity (every wall) ---
    lines.append("")
    lines.append("--- clarity (generic) ---")
    if "TOP IN FORM" in full.upper():
        ok("TOP IN FORM present")
    else:
        bad("TOP IN FORM missing")

    scale_m = SCALE_RE.search(full)
    if scale_m:
        ok(f"scale 1:{scale_m.group(1)} present")
    else:
        bad("scale 1:N missing")

    if "GENERAL NOTES" in full.upper():
        ok("GENERAL NOTES present")
    else:
        bad("GENERAL NOTES missing")
    if "BILL OF MATERIALS" in full.upper() or "BILL OF MATERIAL" in full.upper():
        ok("BOM table present")
    else:
        bad("BOM table missing")
    if "MIN. COVER" in full.upper() or "MIN COVER" in full.upper():
        ok("MIN. COVER present")
    else:
        info("MIN. COVER not found (soft)")

    lines.append("")
    lines.append("--- face names (outer) ---")
    for label, want in FACE_COUNTS_GENERIC.items():
        got = count_label(elev, label)
        if got == 0:
            got = count_label(full, label)
        if got >= want:
            ok(f"{label} count={got}")
        else:
            bad(f"{label} count={got} want>={want}")

    lines.append("")
    lines.append("--- forbidden layout tokens ---")
    for tok in FORBIDDEN_LAYOUT_TOKENS:
        if has_token(elev, tok):
            bad(f"forbidden on elevation: {tok}")
        else:
            ok(f"absent forbidden {tok}")

    if "VIEW END" in elev.upper():
        bad("END 2 view caption still on sheet")
    else:
        ok("no END 2 view caption on elevation")

    lines.append("")
    lines.append("--- N@S math (any printed) ---")
    found_nas = {normalize_nas(k): (k, n, s, t) for k, n, s, t in extract_nas(elev + "\n" + full)}
    if not found_nas:
        info("no N@S strings found on sheet (soft for empty mesh walls)")
    for key, (raw, n, s, total) in found_nas.items():
        if abs(n * s - total) <= 1:
            ok(f"N@S math {raw}: {n}*{s}≈{total}")
        else:
            bad(f"N@S math {raw}: {n}*{s}={n * s} != {total}")

    # --- strict W10-26 fixture ---
    if strict:
        lines.append("")
        lines.append("--- edge marks (W10-26 strict) ---")
        for mark, qty in REQUIRED_EDGE_MARKS.items():
            if not has_token(elev, mark) and not has_token(full, mark):
                bad(f"missing edge mark {mark}")
            elif qty_near_mark(full, mark, qty) or qty_near_mark(elev, mark, qty):
                ok(f"edge mark {mark} qty {qty}")
            elif has_token(elev, mark):
                bad(f"edge mark {mark} present but qty x,{qty}x not found")
            else:
                bad(f"edge mark {mark} only in BOM, not on elevation")

        lines.append("")
        lines.append("--- interior callouts (W10-26 strict) ---")
        for tok in REQUIRED_CALLOUT_TOKENS:
            if has_token(elev, tok) or has_token(full, tok):
                ok(f"callout {tok}")
            else:
                bad(f"missing callout {tok}")

        lines.append("")
        lines.append("--- N@S required (W10-26 strict) ---")
        for req in REQUIRED_NAS:
            key = normalize_nas(req)
            if key in found_nas:
                _, n, s, total = found_nas[key]
                if abs(n * s - total) <= 1:
                    ok(f"N@S {req} (math {n}*{s}={n * s})")
                else:
                    bad(f"N@S {req} math fail {n}*{s}={n * s} printed {total}")
            else:
                bad(f"missing N@S {req}")

        lines.append("")
        lines.append("--- forbidden elev tokens (W10-26 strict) ---")
        for tok in FORBIDDEN_W10_26_ELEV_TOKENS:
            if has_token(elev, tok):
                bad(f"forbidden on elevation: {tok}")
            else:
                ok(f"absent forbidden {tok}")
        for junk in ("1488", "2492", "2482"):
            if re.search(rf"(?<!\d){junk}(?!\d)", elev):
                bad(f"extra elev dim token {junk} (two-tier leftover)")
            else:
                ok(f"no extra elev dim {junk}")

        lines.append("")
        lines.append("--- face names (W10-26 strict) ---")
        for label, want in FACE_COUNTS_W10_26.items():
            got = count_label(elev, label)
            if got == 0:
                got = count_label(full, label)
            if got == want:
                ok(f"{label} count={got}")
            elif got > want:
                bad(f"{label} count={got} want={want} (duplicates)")
            else:
                bad(f"{label} count={got} want={want}")

        if "1:30" in full or "1 : 30" in full:
            ok("scale 1:30 present (W10-26)")
        else:
            bad("scale 1:30 missing (W10-26)")

    # Optional: mark set vs this piece's engineer PDF when provided.
    if eng_full:
        lines.append("")
        lines.append("--- vs engineer mark set ---")
        eng_marks = {squash(m) for m in MARK_RE.findall(eng_full)}
        cand_marks = {squash(m) for m in MARK_RE.findall(full)}
        missing = sorted(eng_marks - cand_marks)
        extra = sorted(cand_marks - eng_marks)
        if not missing:
            ok("all engineer RB* marks present in candidate")
        else:
            for m in missing[:12]:
                bad(f"engineer mark missing in candidate: {m}")
        for m in extra[:8]:
            info(f"candidate mark not in engineer text: {m}")

        lines.append("")
        lines.append("--- vs engineer N@S set ---")
        eng_nas = {normalize_nas(k) for k, _, _, _ in extract_nas(eng_full)}
        cand_nas = set(found_nas.keys())
        missing_nas = sorted(eng_nas - cand_nas)
        if not eng_nas:
            info("engineer PDF had no parseable N@S")
        elif not missing_nas:
            ok("all engineer N@S present in candidate")
        else:
            for nkey in missing_nas[:12]:
                bad(f"engineer N@S missing in candidate: {nkey}")

    doc.close()
    return lines, passes, fails


def write_report(
    path: Path,
    piece: str,
    cand: Path,
    eng: Path | None,
    lines: list[str],
    passes: int,
    fails: int,
    *,
    strict: bool,
) -> None:
    mode = "strict-W10-26" if strict else "generic-clarity"
    header = [
        f"Page 2 placing scorecard — {piece}",
        f"generated: {dt.datetime.now().isoformat(timespec='seconds')}",
        f"mode:      {mode}",
        f"candidate: {cand}",
        f"engineer:  {eng if eng else '(none)'}",
        f"result:    {'PASS' if fails == 0 else 'FAIL'}  passes={passes} fails={fails}",
        "",
    ]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(header + lines) + "\n", encoding="utf-8")


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="Page 2 placing PDF clarity scorecard")
    ap.add_argument("--piece", default="W10-26")
    ap.add_argument("--candidate", required=True, help="Generated Page 2 PDF (…_-_2.pdf)")
    ap.add_argument("--engineer", default="", help="Engineer Rev 2 multi-page PDF for this piece")
    ap.add_argument("--out", default="", help="Scorecard output path")
    ap.add_argument(
        "--strict-w10-26",
        action="store_true",
        help="Force W10-26 Rev 2 mark/callout/N@S fixture even if --piece is different",
    )
    args = ap.parse_args(argv)

    cand = Path(args.candidate)
    if not cand.exists():
        print(f"missing candidate {cand}", file=sys.stderr)
        return 2
    eng = Path(args.engineer) if args.engineer else None
    if eng is not None and not eng.exists():
        print(f"missing engineer {eng}", file=sys.stderr)
        return 2

    strict = is_strict_w10_26(args.piece, args.strict_w10_26)
    lines, passes, fails = score_candidate(cand, eng, args.piece, strict_w10_26=args.strict_w10_26)
    out = Path(args.out) if args.out else cand.parent / f"placing_page2_scorecard_{args.piece}.txt"
    write_report(out, args.piece, cand, eng, lines, passes, fails, strict=strict)
    print(f"[page2-scorecard] {('PASS' if fails == 0 else 'FAIL')} passes={passes} fails={fails} mode={'strict-W10-26' if strict else 'generic'}")
    print(f"[page2-scorecard] wrote {out}")
    for line in lines:
        print(line)
    return 0 if fails == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
