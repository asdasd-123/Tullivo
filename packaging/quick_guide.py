"""Render the print-friendly quick guide using the same robin as the app."""
from pathlib import Path
from io import BytesIO
from struct import unpack_from

from reportlab.lib import colors
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.utils import ImageReader
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen.canvas import Canvas
from reportlab.platypus import Paragraph
from pypdf import PdfReader

project = Path(__file__).resolve().parents[1]
out = project / "output/pdf/Tullivo-Quick-Guide.pdf"
out.parent.mkdir(exist_ok=True, parents=True)
for font, filename in [("Segoe", "segoeui.ttf"), ("SegoeBold", "segoeuib.ttf")]:
    pdfmetrics.registerFont(TTFont(font, str(Path("C:/Windows/Fonts") / filename)))
pdfmetrics.registerFontFamily("Segoe", normal="Segoe", bold="SegoeBold")
icons = (project / "src/Tullivo.Prototype/Family/Tullivo.ico").read_bytes()
entries = unpack_from("<H", icons, 4)[0]
size, offset = unpack_from("<II", icons, 6 + (entries - 1) * 16 + 8)
logo = ImageReader(BytesIO(icons[offset : offset + size]))
ink, leaf, amber, muted = "#15362F", "#17634E", "#B8521F", "#375E51"
line, pale = "#D1E1D8", "#EFF6EF"
w, h = A4
c = Canvas(str(out), pagesize=A4, pageCompression=1)
c.setTitle("Tullivo | Your wildlife photos and videos")
c.setAuthor("Tullivo")
def text(x, y, message, pt=13.5, color=ink, bold=False, right=False):
    c.setFillColor(colors.HexColor(color))
    c.setFont("SegoeBold" if bold else "Segoe", pt)
    (c.drawRightString if right else c.drawString)(x, h - y, message)

def paragraph(top, body, x=83, width=473, pt=13.3, height=18.1):
    p = Paragraph(body, ParagraphStyle("copy", fontName="Segoe", fontSize=pt, textColor=colors.HexColor(ink), leading=height))
    _, block = p.wrap(width, 500)
    p.drawOn(c, x, h - top - block)
    return top + block

def section(y, n, title, body, maximum):
    c.setFillColor(colors.HexColor(leaf))
    c.circle(53, h - y + 5, 13.5, fill=1, stroke=0)
    text(48.5, y, str(n), 14, "#FFFFFF", True)
    text(83, y, title, 17, leaf, True)
    end = paragraph(y + 9, body)
    if end > maximum:
        raise ValueError(f"Section {n} ends at {end:.1f}, allocated {maximum}")
    print(n, end)

def rule(y):
    c.setStrokeColor(colors.HexColor(line))
    c.line(40, h - y, w - 40, h - y)

c.drawImage(logo, 39, h - 85, 46, 46, mask="auto")
text(98, 60, "Tullivo", 23.5, ink, True)
text(98, 80, "Your wildlife photos and videos", 13.2, muted)
text(w - 40, 64, "WINDOWS  /  QUICK GUIDE", 10, leaf, True, True)
rule(102)
section(136, 1, "Plug in your camera card",
        "Open the robin on your desktop and insert the card. If nothing appears, click <b>Import from card</b>, then <b>Choose a folder</b> and select the card.", 213)
section(224, 2, "Check the folder, then choose what to save",
        "<b>Manually choose first</b> lets you click <b>Choose</b> or <b>Skip</b>, then <b>Done</b> and <b>Import chosen</b>. <b>Choose automatically</b> looks for wildlife or people. Check the results before importing as it can miss things. <b>Import everything</b> copies all listed files.", 326)
section(345, 3, "Wait until copying is complete",
        "Leave the card connected until you see the results. If anything failed, keep the card and click <b>Try again</b>. Once the copies are checked, eject the card in Windows. <b>Your originals stay on the card.</b>", 429)
section(452, 4, "Find your favourites",
        "Open <b>My library</b> and click a picture. Use <b>Tags</b> to add an animal or a place. Click the heart to mark a favourite. Back in the library, search for words such as <b>deer garden</b>, or choose <b>Filters</b> to find a date.", 534)
section(556, 5, "Share a photo or video",
        "Open it in <b>My library</b> and click <b>Show in Explorer</b>. Drag the highlighted file into an email to attach it.", 620)
c.setFillColor(colors.HexColor(pale))
c.roundRect(39, h - 700, w - 78, 70, 10, stroke=0, fill=1)
for x, key, caption in [(54, "Left / Right", "Browse pictures"), (215, "Space", "Play or pause"), (353, "Ctrl + Left / Right", "Jump two seconds")]:
    text(x, 657, key, 13.4, leaf, True)
    text(x, 680, caption, 12.7)
text(40, 730, "In Settings", 14.2, amber, True)
end = paragraph(741, "Tick <b>Open Tullivo when I insert a camera card</b> and click <b>Save settings</b> to open the app automatically. To update, click <b>Check for updates</b> and follow the prompts.",
                40, w - 80, pt=12.8, height=17.5)
if end > 805:
    raise ValueError("Footer overflow")
c.showPage()
c.save()
pdf = PdfReader(out)
assert len(pdf.pages) == 1
extracted = " ".join(pdf.pages[0].extract_text().split())
for phrase in ["My library", "Check for updates", "Manually choose first", "Choose automatically", "Import chosen", "Your originals stay on the card", "Show in Explorer"]:
    assert phrase in extracted, phrase
print(out)
