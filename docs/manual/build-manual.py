#!/usr/bin/env python3
"""Build the SharpPortico manual as a PDF.

Pipeline
--------
    docs/manual/src/*.md   (ordered by file name)
        -> python-markdown            (tables, attr_list, md_in_html)
        -> Pygments                   (every fenced block, language-labelled)
        -> one HTML document          (cover + contents + body, manual.css)
        -> Chrome --print-to-pdf      (A4, real page boxes, no browser chrome)
        -> pypdf                      (contents page numbers, running footer,
                                       outline/bookmarks, document metadata)

Two passes are made over Chrome. The first lays the document out with placeholder
page numbers in the contents; heading text is then located in the produced PDF by
extracting each page's text, so the numbers in the second pass are measured rather
than estimated. Page geometry is unchanged by the substitution (the numbers are
right-aligned in a fixed-width column), so the second layout has the same pagination
as the first; the result is verified and rebuilt once more if it does not.

Usage
-----
    python docs/manual/build-manual.py                 # build the manual PDF
    python docs/manual/build-manual.py --guide         # build docs/GUIDE.md as a PDF
    python docs/manual/build-manual.py --handleiding   # build docs/HANDLEIDING.md as a PDF
    python docs/manual/build-manual.py --keep-html     # also keep build/manual.html
    python docs/manual/build-manual.py --no-stamp      # skip footer/bookmarks

Requires: python-markdown, pygments, pypdf, and Chrome or Edge (headless print).
"""

from __future__ import annotations

import argparse
import html
import os
import re
import shutil
import subprocess
import sys
import tempfile
import unicodedata
from pathlib import Path

try:
    import markdown
    from markdown.extensions.toc import slugify
    from pygments import highlight
    from pygments.formatters import HtmlFormatter
    from pygments.lexers import get_lexer_by_name
    from pygments.lexers.special import TextLexer
    from pygments.util import ClassNotFound
    from pypdf import PdfReader, PdfWriter, PageObject
    from pypdf.generic import (
        DecodedStreamObject,
        DictionaryObject,
        NameObject,
        NumberObject,
    )
except ImportError as exc:  # pragma: no cover - environment problem, not a build path
    sys.exit(f"missing dependency: {exc}. pip install markdown pygments pypdf")

ROOT = Path(__file__).resolve().parent            # docs/manual
DOCS = ROOT.parent                                # docs
REPO = DOCS.parent                                # repository root
SRC = ROOT / "src"
BUILD = ROOT / "build"
CSS = ROOT / "manual.css"
LOGO = DOCS / "assets" / "SharpPortico.jpg"

def product_version() -> str:
    """The one version, read from the file that defines it rather than repeated here."""
    props = REPO / "Directory.Build.props"
    found = re.search(
        r"<SharpPorticoProductVersion>([^<]+)</SharpPorticoProductVersion>",
        props.read_text(encoding="utf-8"),
    )
    if not found:
        sys.exit(f"no SharpPorticoProductVersion in {props}")
    return found.group(1).strip()


VERSION = product_version()
PRODUCT = "SharpPortico"
MANUAL_TITLE = f"SharpPortico {VERSION} — The Manual"

# What the cover, the contents note, the footer and the PDF metadata say. The guide
# (--guide) and the Dutch handleiding (--handleiding) swap these for their own words; the
# layout below is shared by all three.
DOCUMENT_LANG = "en"
DOCUMENT_LABEL = "The Manual"
DOCUMENT_DESCRIPTION = (
    "The complete SharpPortico manual: OpenAPI to gRPC mapping, generated C#, proxy gateway, "
    "CLI and diagnostics."
)
DOCUMENT_SUBJECT = "OpenAPI to gRPC: mapping rules, generated code, proxy gateway, CLI, diagnostics"
DOCUMENT_KEYWORDS = f"SharpPortico, gRPC, OpenAPI, protobuf, C#, source generator, manual, {VERSION}"
COVER_TITLE_HTML = "The SharpPortico<br />Manual"
COVER_SUBTITLE_HTML = (
    "OpenAPI contracts, turned into protobuf messages, gRPC services,\n"
    "  generated C# clients and a REST gateway &mdash; at build time, with no reflection."
)
COVER_PROMISES = [
    "Every option, every mapping rule, every diagnostic &mdash; with the code it produces",
    "A deep dive into the mapping: scalars, shapes, names, presence, operations",
    "Using the generated messages, servers, clients and the proxy gateway",
    "Complete worked example: one specification from YAML to running client",
]
COVER_VERSION_LABEL = "Version"
COVER_IMPRINT_HTML = (
    f"{PRODUCT} is published as <strong>SharpPortico.SourceGenerator</strong>, "
    f"<strong>SharpPortico.Runtime</strong> and <strong>SharpPortico.Cli</strong> on nuget.org.<br />"
    f"This manual describes version {VERSION} exactly. Code shown as generated output is "
    "copied from a build of this version."
)
TOC_TITLE = "Contents"
TOC_MARKER = "cover is page 1"
TOC_NOTE = (
    "Page numbers are the physical pages of this PDF; the cover is page 1. "
    "Every chapter starts on a new page. The running footer is added after printing."
)
PAGE_TEXT = "Page {page} of {total}"

LANGUAGE_LABELS = {
    "csharp": "C#",
    "cs": "C#",
    "protobuf": "proto",
    "proto": "proto",
    "yaml": "YAML",
    "yml": "YAML",
    "json": "JSON",
    "bash": "shell",
    "sh": "shell",
    "shell": "shell",
    "powershell": "PowerShell",
    "ps1": "PowerShell",
    "xml": "MSBuild / XML",
    "msbuild": "MSBuild / XML",
    "text": "text",
    "console": "console",
    "ini": "editorconfig",
    "editorconfig": "editorconfig",
}

# A block longer than this may break across pages; keeping it whole would leave a
# half-empty page and push the following prose further away from its heading.
WRAP_AFTER_LINES = 34

FENCE = re.compile(r"^```([A-Za-z0-9_+.-]*)[ \t]*\n(.*?)^```[ \t]*$", re.S | re.M)


def highlight_code(code: str, language: str) -> str:
    """One fenced block as the HTML the stylesheet expects."""
    language = (language or "text").lower()
    try:
        lexer = get_lexer_by_name(language)
    except ClassNotFound:
        lexer = TextLexer()

    body = highlight(code, lexer, HtmlFormatter(nowrap=True))
    label = LANGUAGE_LABELS.get(language, language)
    wrap = " wrap" if code.count("\n") > WRAP_AFTER_LINES else ""
    return (
        f'<div class="codeblock{wrap}" data-lang="{html.escape(label)}">'
        f'<span class="lang">{html.escape(label)}</span>'
        f"<pre><code>{body}</code></pre></div>\n"
    )


def expand_fences(text: str) -> str:
    """Replace every fenced block with highlighted HTML before markdown runs.

    The block is emitted as raw HTML, which python-markdown passes through
    verbatim; doing it before the markdown pass means the code inside is never
    seen as markdown and never needs escaping twice.
    """
    def repl(match: re.Match[str]) -> str:
        language, code = match.group(1), match.group(2)
        if not code.endswith("\n"):
            code += "\n"
        return highlight_code(code, language)

    return FENCE.sub(repl, text)


def convert_text(text: str) -> str:
    """One markdown document to HTML."""
    text = expand_fences(text)
    return markdown.markdown(
        text,
        extensions=["tables", "attr_list", "md_in_html", "sane_lists", "toc"],
        output_format="html5",
    )


def convert(path: Path) -> str:
    """One chapter file to HTML."""
    return convert_text(path.read_text(encoding="utf-8"))


def slug(text: str) -> str:
    """The id the TOC links to; matches what markdown's own slugify would do."""
    plain = re.sub(r"<[^>]+>", "", text)
    return slugify(plain, "-")


def collect_headings(body_html: str) -> list[tuple[int, str, str]]:
    """Every h1/h2 in document order, as (level, text, id)."""
    found: list[tuple[int, str, str]] = []
    for match in re.finditer(
        r"<h([123])(?:\s+id=\"([^\"]*)\")?[^>]*>(.*?)</h\1>", body_html, re.S
    ):
        level = int(match.group(1))
        existing = match.group(2)
        inner = match.group(3)
        plain = html.unescape(re.sub(r"<[^>]+>", "", inner)).strip()
        if level == 1 and plain == "Contents":
            continue
        found.append((level, plain, existing or slug(plain)))
    return found


def uniquify_heading_ids(body_html: str, used: set[str]) -> str:
    """Give every heading an id that is unique across the whole book.

    Markdown's toc extension makes ids unique within one file, not across chapters, so two chapters with
    a \"What is not generated\" section would otherwise share one id - and the contents would link both
    entries to whichever page was measured last.
    """
    heading = re.compile(r"<h([123])([^>]*)>")

    def replace(match: re.Match[str]) -> str:
        level, attributes = match.group(1), match.group(2)
        id_match = re.search(r'\bid="([^"]*)"', attributes)
        base = id_match.group(1) if id_match else "section"
        candidate = base
        suffix = 1
        while candidate in used:
            candidate = f"{base}-{suffix}"
            suffix += 1
        used.add(candidate)

        if id_match:
            attributes = attributes[: id_match.start(1)] + candidate + attributes[id_match.end(1):]
        else:
            attributes = f' id="{candidate}"' + attributes
        return f"<h{level}{attributes}>"

    return heading.sub(replace, body_html)


def cover_html() -> str:
    logo = LOGO.as_uri() if LOGO.exists() else ""
    image = f'<img class="logo" src="{logo}" alt="SharpPortico" />' if logo else ""
    promises = "\n".join(f"    <li>{item}</li>" for item in COVER_PROMISES)
    return f"""
<div class="cover">
  {image}
  <h1 class="title">{COVER_TITLE_HTML}</h1>
  <div class="rule"></div>
  <div class="version">{COVER_VERSION_LABEL} {VERSION} &middot; .NET 11</div>
  <p class="subtitle">{COVER_SUBTITLE_HTML}</p>
  <ul class="promise">
{promises}
  </ul>
  <div class="imprint">
    {COVER_IMPRINT_HTML}
  </div>
</div>
"""


def toc_html(headings: list[tuple[int, str, str]], pages: dict[str, int] | None) -> str:
    rows = ['<div class="toc-page">', f'<h1 id="contents">{TOC_TITLE}</h1>']
    for level, title, anchor in headings:
        if level > 2:
            continue
        number = f'{pages.get(anchor, "")}' if pages else "&middot;"
        rows.append(
            f'<div class="toc-entry lvl{level}">'
            f'<span class="title"><a href="#{anchor}">{html.escape(title)}</a></span>'
            f'<span class="dots"></span><span class="pg">{number}</span></div>'
        )
    rows.append(
        f'<p class="toc-note">{TOC_NOTE}</p>'
    )
    rows.append("</div>")
    return "\n".join(rows)


def assemble(headings, bodies: list[str], pages=None) -> str:
    body = "\n".join(bodies)
    return f"""<!DOCTYPE html>
<html lang="{DOCUMENT_LANG}">
<head>
<meta charset="utf-8" />
<title>{html.escape(MANUAL_TITLE)}</title>
<meta name="author" content="MPCoreDeveloper" />
<meta name="description" content="{html.escape(DOCUMENT_DESCRIPTION)}" />
<link rel="stylesheet" href="{CSS.as_uri()}" />
</head>
<body>
{cover_html()}
{toc_html(headings, pages)}
<main class="manual-body">
{body}
</main>
</body>
</html>
"""


CHROME_CANDIDATES = [
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    os.path.expandvars(r"%LOCALAPPDATA%\Google\Chrome\Application\chrome.exe"),
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
]


def find_chrome() -> str:
    for candidate in CHROME_CANDIDATES:
        if candidate and Path(candidate).exists():
            return candidate
    for name in ("chrome", "chrome.exe", "msedge", "msedge.exe"):
        found = shutil.which(name)
        if found:
            return found
    sys.exit("no Chrome or Edge found: the PDF is printed by a browser engine")


def render(html_text: str, out: Path) -> None:
    """Print one HTML document to PDF with a headless browser."""
    page = BUILD / "manual.html"
    page.write_text(html_text, encoding="utf-8")
    out.parent.mkdir(parents=True, exist_ok=True)
    if out.exists():
        out.unlink()

    profile = tempfile.mkdtemp(prefix="sharpportico-manual-")
    try:
        command = [
            find_chrome(),
            "--headless=new",
            "--disable-gpu",
            "--no-sandbox",
            "--no-first-run",
            "--disable-extensions",
            "--no-pdf-header-footer",
            "--print-to-pdf-no-header",
            "--run-all-compositor-stages-before-draw",
            "--virtual-time-budget=20000",
            f"--user-data-dir={profile}",
            f"--print-to-pdf={out}",
            page.as_uri(),
        ]
        result = subprocess.run(command, capture_output=True, text=True, timeout=300)
    finally:
        shutil.rmtree(profile, ignore_errors=True)

    if not out.exists():
        sys.stderr.write(result.stdout + "\n" + result.stderr + "\n")
        sys.exit("the browser did not produce a PDF")


def normalise(line: str) -> str:
    text = unicodedata.normalize("NFKC", line)
    return re.sub(r"\s+", " ", text).strip()


def body_start(pdf: Path) -> int:
    """The first page of the body: everything before it is cover and contents."""
    pages = [normalise(p.extract_text() or "") for p in PdfReader(str(pdf)).pages]
    for index, text in enumerate(pages):
        if TOC_MARKER in text:
            return index + 1
    return 1


def heading_page(pages: list[str], wanted: str, cursor: int) -> int | None:
    """The first page at or after `cursor` that carries `wanted`, as a line and then - a heading broken over
    two lines - as part of the page's text."""
    for index in range(cursor, len(pages)):
        if wanted and wanted in pages[index].splitlines():
            return index
    for index in range(cursor, len(pages)):
        if wanted and wanted in pages[index]:
            return index
    return None


def locate_pages(pdf: Path, headings, start: int = 0) -> tuple[dict[str, int], int]:
    """Find the page each heading starts on, by reading the produced PDF's text."""
    pages = [normalise(page.extract_text() or "") for page in PdfReader(str(pdf)).pages]
    hits: dict[str, int] = {}
    cursor = start
    for _level, title, anchor in headings:
        found = heading_page(pages, normalise(title), cursor)
        if found is None:
            hits[anchor] = cursor + 1          # keep the order and move on
        else:
            hits[anchor] = found + 1
            cursor = found
    return hits, len(pages)


def pdf_string(text: str) -> str:
    """A PDF literal string: only WinAnsi-representable characters survive."""
    safe = text.encode("latin-1", "replace").decode("latin-1")
    return safe.replace("\\", r"\\").replace("(", r"\(").replace(")", r"\)")


def footer_overlay(writer: PdfWriter, width: float, height: float, left: str, right: str):
    """A transparent page carrying the running footer, ready to be merged."""
    overlay = PageObject.create_blank_page(width=width, height=height)

    font = DictionaryObject()
    font[NameObject("/Type")] = NameObject("/Font")
    font[NameObject("/Subtype")] = NameObject("/Type1")
    font[NameObject("/BaseFont")] = NameObject("/Helvetica")
    font[NameObject("/Encoding")] = NameObject("/WinAnsiEncoding")
    font_ref = writer._add_object(font)

    resources = DictionaryObject()
    resources[NameObject("/Font")] = DictionaryObject({NameObject("/F1"): font_ref})
    overlay[NameObject("/Resources")] = resources

    margin = 48.2                       # 17mm, the same inset as the stylesheet
    baseline = 30.0
    size = 8.0
    rule_y = baseline + 12.0

    # Helvetica averages a little under half an em per glyph; the estimate only has
    # to place the right-hand footer, and a millimetre of drift is invisible.
    right_width = 0.5 * size * len(right)
    right_x = width - margin - right_width

    operations = [
        "q",
        "0.85 0.82 0.90 RG",
        "0.4 w",
        f"{margin:.2f} {rule_y:.2f} m {width - margin:.2f} {rule_y:.2f} l S",
        "0.42 0.34 0.55 rg",
        f"BT /F1 {size:.2f} Tf 1 0 0 1 {margin:.2f} {baseline:.2f} Tm ({pdf_string(left)}) Tj ET",
        f"BT /F1 {size:.2f} Tf 1 0 0 1 {right_x:.2f} {baseline:.2f} Tm ({pdf_string(right)}) Tj ET",
        "Q",
    ]

    stream = DecodedStreamObject()
    stream.set_data("\n".join(operations).encode("latin-1", "replace"))
    overlay[NameObject("/Contents")] = writer._add_object(stream)
    return overlay


def stamp(source: Path, target: Path, headings) -> None:
    """Add the running footer, the outline and the document metadata."""
    writer = PdfWriter()
    writer.append(PdfReader(str(source)))

    total = len(writer.pages)
    for index, page in enumerate(writer.pages):
        if index == 0:                  # the cover carries no footer
            continue
        overlay = footer_overlay(
            writer,
            float(page.mediabox.width),
            float(page.mediabox.height),
            f"SharpPortico {VERSION}  |  {DOCUMENT_LABEL}",
            PAGE_TEXT.format(page=index + 1, total=total),
        )
        page.merge_page(overlay)

    # Outline: parts (h1) with their sections (h2) and sub-sections (h3) beneath.
    page_text = [normalise(p.extract_text() or "") for p in PdfReader(str(source)).pages]
    cursor = body_start(source)     # skip the cover and contents; every heading is in the body
    parents: dict[int, object] = {}
    for level, title, _anchor in headings:
        wanted = normalise(title)
        found = cursor
        for index in range(cursor, len(page_text)):
            if wanted and wanted in page_text[index]:
                found = index
                break
        cursor = found
        parents[level] = writer.add_outline_item(title, found, parent=parents.get(level - 1))

    writer.add_metadata(
        {
            "/Title": MANUAL_TITLE,
            "/Author": "MPCoreDeveloper",
            "/Subject": DOCUMENT_SUBJECT,
            "/Keywords": DOCUMENT_KEYWORDS,
            "/Creator": "SharpPortico manual builder (markdown + Chrome + pypdf)",
            "/Producer": "Chrome print-to-pdf, stamped with pypdf",
        }
    )

    with open(target, "wb") as handle:
        writer.write(handle)


def configure_guide() -> None:
    """The cover, contents note, footer and metadata for the guide build."""
    global MANUAL_TITLE, DOCUMENT_LANG, DOCUMENT_LABEL, DOCUMENT_DESCRIPTION
    global DOCUMENT_SUBJECT, DOCUMENT_KEYWORDS, COVER_TITLE_HTML, COVER_SUBTITLE_HTML
    global COVER_PROMISES, COVER_VERSION_LABEL, COVER_IMPRINT_HTML, TOC_TITLE, TOC_MARKER
    global TOC_NOTE, PAGE_TEXT

    MANUAL_TITLE = f"SharpPortico {VERSION} — The Guide"
    DOCUMENT_LANG = "en"
    DOCUMENT_LABEL = "The Guide"
    DOCUMENT_DESCRIPTION = (
        "The SharpPortico guide: installing, quick start, mapping, server, client, proxy gateway, "
        "CLI, diagnostics and recipes, with the file each example comes from."
    )
    DOCUMENT_SUBJECT = "A practical guide to SharpPortico: OpenAPI to gRPC, with examples from the repository"
    DOCUMENT_KEYWORDS = f"SharpPortico, gRPC, OpenAPI, protobuf, C#, source generator, guide, {VERSION}"
    COVER_TITLE_HTML = "The SharpPortico<br />Guide"
    COVER_SUBTITLE_HTML = (
        "A practical route from an OpenAPI document to a running gRPC service:\n"
        "  installing, the mapping, server, client, the proxy gateway and the command line."
    )
    COVER_PROMISES = [
        "A five-minute path from a package reference to a working client",
        "The mapping, shown with the input that exercises it",
        "Server, client, proxy gateway, CLI, diagnostics and recipes",
        "Every example names the file in this repository it comes from",
    ]
    COVER_VERSION_LABEL = "Version"
    COVER_IMPRINT_HTML = (
        f"{PRODUCT} is published as <strong>SharpPortico.SourceGenerator</strong>, "
        f"<strong>SharpPortico.Runtime</strong> and <strong>SharpPortico.Cli</strong> on nuget.org.<br />"
        f"This guide describes version {VERSION} exactly. Code shown as generated output is "
        "copied from a build of this version."
    )
    TOC_TITLE = "Contents"
    TOC_MARKER = "cover is page 1"
    TOC_NOTE = (
        "Page numbers are the physical pages of this PDF; the cover is page 1. "
        "The running footer is added after printing."
    )
    PAGE_TEXT = "Page {page} of {total}"


def configure_handleiding() -> None:
    """The cover, contents note, footer and metadata for the Dutch handleiding."""
    global MANUAL_TITLE, DOCUMENT_LANG, DOCUMENT_LABEL, DOCUMENT_DESCRIPTION
    global DOCUMENT_SUBJECT, DOCUMENT_KEYWORDS, COVER_TITLE_HTML, COVER_SUBTITLE_HTML
    global COVER_PROMISES, COVER_VERSION_LABEL, COVER_IMPRINT_HTML, TOC_TITLE, TOC_MARKER
    global TOC_NOTE, PAGE_TEXT

    MANUAL_TITLE = f"SharpPortico {VERSION} — De Handleiding"
    DOCUMENT_LANG = "nl"
    DOCUMENT_LABEL = "De Handleiding"
    DOCUMENT_DESCRIPTION = (
        "De Nederlandse handleiding voor SharpPortico: installeren, snelstart, mapping, server, "
        "client, proxy-gateway, CLI, diagnostiek en recepten, met per voorbeeld het bestand in de repository."
    )
    DOCUMENT_SUBJECT = "Een praktische handleiding voor SharpPortico: OpenAPI naar gRPC, met voorbeelden uit de repository"
    DOCUMENT_KEYWORDS = f"SharpPortico, gRPC, OpenAPI, protobuf, C#, source generator, handleiding, Nederlands, {VERSION}"
    COVER_TITLE_HTML = "De SharpPortico<br />Handleiding"
    COVER_SUBTITLE_HTML = (
        "Een praktische route van een OpenAPI-document naar een werkende gRPC-service:\n"
        "  installeren, de mapping, server, client, de proxy-gateway en de opdrachtregel."
    )
    COVER_PROMISES = [
        "Een pad van vijf minuten van pakketreferentie naar een werkende client",
        "De mapping, met de invoer die elke regel uitoefent",
        "Server, client, proxy-gateway, CLI, diagnostiek en recepten",
        "Elk voorbeeld noemt het bestand in deze repository waar het vandaan komt",
    ]
    COVER_VERSION_LABEL = "Versie"
    COVER_IMPRINT_HTML = (
        f"{PRODUCT} verschijnt als <strong>SharpPortico.SourceGenerator</strong>, "
        f"<strong>SharpPortico.Runtime</strong> en <strong>SharpPortico.Cli</strong> op nuget.org.<br />"
        f"Deze handleiding beschrijft versie {VERSION} precies. Code die als gegenereerde uitvoer staat, "
        "is overgenomen uit een build van deze versie."
    )
    TOC_TITLE = "Inhoud"
    TOC_MARKER = "de cover is pagina 1"
    TOC_NOTE = (
        "Paginanummers zijn de fysieke pagina's van deze PDF; de cover is pagina 1. "
        "De lopende voettekst wordt na het printen toegevoegd."
    )
    PAGE_TEXT = "Pagina {page} van {total}"


def document_markdown(path: Path) -> str:
    """One single-file document as the PDF wants it.

    The cover carries the title, and the generated contents replaces the markdown one, so neither
    is repeated in the body. The repository notes in the blockquote (links to the manual and the
    other-language edition) are left out of the printed version for the same reason.
    """
    text = path.read_text(encoding="utf-8").replace("\r\n", "\n")
    kept: list[str] = []
    in_quote = False
    in_contents = False
    contents_seen = False
    for index, line in enumerate(text.split("\n")):
        if index == 0 and line.startswith("# "):
            continue
        if line.startswith(">") and not contents_seen:
            in_quote = True
            continue
        if in_quote:
            if line.strip() == "":
                in_quote = False
            continue
        if line.strip() == "## Contents" or line.strip() == "## Inhoud":
            contents_seen = True
            in_contents = True
            continue
        if in_contents:
            if line.strip() == "---":
                in_contents = False
            continue
        kept.append(line)
    return "\n".join(kept)


def build(documents: list[str], out: Path, keep_html: bool, add_stamp: bool, label: str) -> int:
    """Lay out, print, number and stamp one document collection."""
    BUILD.mkdir(parents=True, exist_ok=True)

    bodies = [convert_text(text) for text in documents]
    used_anchors: set[str] = set()
    bodies = [uniquify_heading_ids(body, used_anchors) for body in bodies]
    headings: list[tuple[int, str, str]] = []
    for body in bodies:
        headings.extend(collect_headings(body))

    # Pass 1: layout with placeholder numbers, so the body's pagination is final.
    first = BUILD / "pass1.pdf"
    render(assemble(headings, bodies), first)
    start = body_start(first)
    pages, _total = locate_pages(first, headings, start)

    # Pass 2: the measured numbers. Layout must not move; verify, and settle if it did.
    second = BUILD / "pass2.pdf"
    render(assemble(headings, bodies, pages), second)
    for _ in range(2):
        measured, _total = locate_pages(second, headings, start)
        if measured == pages:
            break
        pages = measured
        render(assemble(headings, bodies, pages), second)

    if add_stamp:
        stamp(second, out, headings)
    else:
        shutil.copyfile(second, out)

    if not keep_html:
        (BUILD / "manual.html").unlink(missing_ok=True)

    # Verify what was written: it must reopen, keep its pages, and carry the footer.
    check = PdfReader(str(out))
    text = check.pages[min(1, len(check.pages) - 1)].extract_text() or ""
    expected_footer = PAGE_TEXT.format(page=2, total=len(check.pages))
    footer_ok = expected_footer in text or len(check.pages) < 2

    print(f"{label:<9}: {len(documents)}")
    print(f"headings : {len(headings)} (contents lists {sum(1 for h in headings if h[0] <= 2)})")
    print(f"pages    : {len(check.pages)}")
    print(f"footer   : {'ok' if footer_ok else 'MISSING'}")
    print(f"output   : {out} ({out.stat().st_size / 1024:.0f} KB)")
    return 0 if footer_ok else 1


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Build the SharpPortico manual, guide or handleiding PDF.")
    parser.add_argument("--out", default=None, help="output PDF (the default depends on the mode)")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--guide", action="store_true", help="build the English guide (docs/GUIDE.md)")
    mode.add_argument("--handleiding", action="store_true", help="build the Dutch handleiding (docs/HANDLEIDING.md)")
    parser.add_argument("--keep-html", action="store_true", help="keep build/manual.html")
    parser.add_argument("--no-stamp", action="store_true", help="skip footer, outline and metadata")
    args = parser.parse_args(argv)

    if args.guide or args.handleiding:
        source = DOCS / ("GUIDE.md" if args.guide else "HANDLEIDING.md")
        if not source.exists():
            print(f"no document at {source}")
            return 1
        if args.guide:
            configure_guide()
            default_out = DOCS / f"SharpPortico-Guide-{VERSION}.pdf"
        else:
            configure_handleiding()
            default_out = DOCS / f"SharpPortico-Handleiding-{VERSION}.pdf"
        documents = [document_markdown(source)]
        label = "sources"
    else:
        sources = sorted(SRC.glob("*.md"))
        if not sources:
            print(f"no chapters in {SRC}")
            return 1
        documents = [path.read_text(encoding="utf-8") for path in sources]
        label = "chapters"
        default_out = DOCS / f"SharpPortico-Manual-{VERSION}.pdf"

    out = Path(args.out).resolve() if args.out else default_out.resolve()
    return build(documents, out, args.keep_html, not args.no_stamp, label)


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
