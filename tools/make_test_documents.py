"""Edge-case PDFs for the document tests (tests/Fakeify.Tests/documents). Everything in them is invented.

    pip install reportlab pillow
    python tools/make_test_documents.py
"""
import io, os
from reportlab.lib.pagesizes import A4
from reportlab.pdfgen import canvas
from reportlab.lib.colors import black, white
from PIL import Image, ImageDraw

OUT = os.path.join(os.path.dirname(__file__), "..", "tests", "Fakeify.Tests", "documents")
os.makedirs(OUT, exist_ok=True)
w, h = A4


def scan_image(lines):
    img = Image.new("L", (850, 400), 255)
    d = ImageDraw.Draw(img)
    for i, line in enumerate(lines):
        d.text((30, 30 + i * 40), line, fill=0)
    buf = io.BytesIO(); img.save(buf, "PNG"); buf.seek(0)
    return buf


def tricky():
    c = canvas.Canvas(os.path.join(OUT, "tricky.pdf"), pagesize=A4)
    c.setTitle("Payslip Rebecca Thornfield"); c.setAuthor("Rebecca Thornfield"); c.setSubject("IBAN NL91 ABNA 0417 1643 00")

    # Page 1: text inside a form XObject, a filled-in form field, a mailto link.
    c.beginForm("letterhead")
    c.setFont("Helvetica-Bold", 14); c.drawString(40, h - 50, "Payslip for Rebecca Thornfield")
    c.setFont("Helvetica", 10); c.drawString(40, h - 66, "Employee number 88213407  ·  NI number QQ 12 34 56 C")
    c.endForm()
    c.doForm("letterhead")
    c.setFont("Helvetica", 10)
    c.drawString(40, h - 100, "Net pay this month: €2,914.37 paid to IBAN NL91 ABNA 0417 1643 00")
    c.drawString(40, h - 116, "Paid on 28/03/2025 to account holder Rebecca Thornfield, Keizersgracht 221, 1016 DV Amsterdam")
    c.acroForm.textfield(name="employee", value="Rebecca Thornfield", x=40, y=h - 170, width=220, height=20, borderWidth=1, forceBorder=True)
    c.acroForm.textfield(name="iban", value="NL91 ABNA 0417 1643 00", x=280, y=h - 170, width=220, height=20, borderWidth=1, forceBorder=True)
    c.drawString(40, h - 200, "Questions: payroll@thornfield-consulting.example")
    c.linkURL("mailto:rebecca.thornfield@example-mail.nl", (40, h - 204, 300, h - 190))
    c.showPage()

    # Page 2: a "scan" with an invisible OCR text layer on top (how scanners make searchable PDFs).
    c.drawImage(__import__("reportlab.lib.utils", fromlist=["ImageReader"]).ImageReader(scan_image(
        ["Rebecca Thornfield", "Balance EUR 12,480.55", "IBAN NL91 ABNA 0417 1643 00"])), 40, h - 400, 500, 235)
    t = c.beginText(70, h - 200)
    t.setTextRenderMode(3); t.setFont("Helvetica", 12)
    for line in ["Rebecca Thornfield", "Balance EUR 12,480.55", "IBAN NL91 ABNA 0417 1643 00"]:
        t.textLine(line); t.moveCursor(0, 11)
    c.drawText(t)
    c.showPage()

    # Page 3: only a picture (a scan without text).
    c.drawImage(__import__("reportlab.lib.utils", fromlist=["ImageReader"]).ImageReader(scan_image(
        ["Rebecca Thornfield", "Sort code 40-11-62  Account 70885123"])), 40, h - 400, 500, 235)
    c.showPage()
    c.save()


if __name__ == "__main__":
    tricky()
    print("written to", os.path.abspath(OUT))
