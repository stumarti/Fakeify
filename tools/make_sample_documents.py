"""Generate the sample documents in samples/documents (all people, accounts and companies are invented).

    pip install reportlab python-docx openpyxl
    python tools/make_sample_documents.py
"""
import os
from reportlab.lib.pagesizes import A4, letter
from reportlab.pdfgen import canvas
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont

OUT = os.path.join(os.path.dirname(__file__), "..", "samples", "documents")
os.makedirs(OUT, exist_ok=True)

FONT = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
FONT_BOLD = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
pdfmetrics.registerFont(TTFont("Body", FONT))          # embedded, subset — like most real statements
pdfmetrics.registerFont(TTFont("BodyBold", FONT_BOLD))

TRANSACTIONS = [
    ("02 Nov 2024", "Opening balance", "", "", "4,215.80"),
    ("03 Nov 2024", "CARD 4821 TESCO STORES 2271 LONDON", "56.12", "", "4,159.68"),
    ("05 Nov 2024", "FASTER PAYMENT FROM MARGARET HOLLOWAY REF RENT NOV", "", "1,250.00", "5,409.68"),
    ("07 Nov 2024", "DIRECT DEBIT THAMES WATER 774421093", "38.50", "", "5,371.18"),
    ("11 Nov 2024", "TRANSFER TO GB29 NWBK 6016 1331 9268 19", "500.00", "", "4,871.18"),
    ("14 Nov 2024", "SALARY HARTWELL ENGINEERING LTD", "", "3,482.66", "8,353.84"),
    ("18 Nov 2024", "CARD 4821 PRET A MANGER 0412", "8.95", "", "8,344.89"),
    ("21 Nov 2024", "STANDING ORDER J PEMBERTON SAVINGS", "250.00", "", "8,094.89"),
    ("25 Nov 2024", "ATM WITHDRAWAL 25NOV HIGH ST KINGSTON", "100.00", "", "7,994.89"),
    ("28 Nov 2024", "CARD 4821 AMAZON MKTPLACE 2K91J7", "64.99", "", "7,929.90"),
]


def statement():
    c = canvas.Canvas(os.path.join(OUT, "bank-statement.pdf"), pagesize=A4)
    c.setTitle("Statement for Mr Oliver Ashcombe")
    c.setAuthor("Ashcombe Personal Banking")
    w, h = A4
    c.setFont("BodyBold", 16); c.drawString(40, h - 50, "Northbridge Bank")
    c.setFont("Body", 9);     c.drawString(40, h - 64, "1 Riverside Plaza, Manchester M3 3HF  ·  0161 496 0732")
    # Address block
    c.setFont("Body", 10)
    y = h - 110
    for line in ["Mr Oliver Ashcombe", "14 Linden Grove", "Kingston upon Thames", "KT2 6QH"]:
        c.drawString(40, y, line); y -= 13
    # Account details box
    c.setFont("BodyBold", 10); c.drawString(330, h - 110, "Account details")
    c.setFont("Body", 9)
    details = [("Account name", "Oliver J Ashcombe"), ("Sort code", "20-45-77"), ("Account number", "41823760"),
               ("IBAN", "GB33 BUKB 2020 1555 5555 55"), ("BIC", "BUKBGB22"), ("Statement period", "01/11/2024 to 30/11/2024")]
    y = h - 124
    for k, v in details:
        c.drawString(330, y, k); c.drawString(430, y, v); y -= 12
    c.setFont("BodyBold", 11); c.drawString(40, h - 210, "Your transactions")
    c.setFont("BodyBold", 8.5)
    cols = [40, 110, 380, 450, 520]
    for x, t in zip(cols, ["Date", "Description", "Paid out", "Paid in", "Balance"]):
        c.drawString(x, h - 228, t)
    c.setFont("Body", 8.5)
    y = h - 244
    for row in TRANSACTIONS:
        for x, t in zip(cols, row):
            if t: c.drawString(x, y, t)
        y -= 14
    c.setFont("Body", 8)
    c.drawString(40, 60, "Northbridge Bank plc. Registered in England No. 04477125. Authorised by the Prudential Regulation Authority.")
    c.drawString(40, 48, "Questions? Call 0161 496 0732 or email help@northbridge-bank.example")
    c.drawRightString(w - 40, 30, "Page 1 of 2")
    c.showPage()

    # Page 2: summary, with some text drawn one character at a time (as some generators do)
    c.setFont("BodyBold", 12); c.drawString(40, h - 60, "Account summary for Oliver Ashcombe")
    c.setFont("Body", 10)
    y = h - 90
    for k, v in [("Opening balance", "£4,215.80"), ("Money in", "£4,732.66"), ("Money out", "£1,018.56"), ("Closing balance", "£7,929.90")]:
        c.drawString(40, y, k); c.drawRightString(300, y, v); y -= 16
    c.drawString(40, y - 10, "Overdraft limit:")
    x = 140
    for ch in "£1,500.00":                       # one text object per character
        c.drawString(x, y - 10, ch); x += pdfmetrics.stringWidth(ch, "Body", 10)
    c.setFont("Helvetica", 10)                 # a standard (not embedded) font
    c.drawString(40, y - 40, "Card ending 4821 expires 08/27. Contact: oliver.ashcombe@example-mail.co.uk, 07700 900461")
    c.drawString(40, y - 56, "Dear Oliver, thank you for banking with us. Your next statement will be issued on 31/12/2024.")
    c.setFont("Body", 8); c.drawRightString(w - 40, 30, "Page 2 of 2")
    c.showPage()
    c.save()


def invoice():
    c = canvas.Canvas(os.path.join(OUT, "invoice.pdf"), pagesize=letter)
    w, h = letter
    c.setFont("Helvetica-Bold", 18); c.drawString(50, h - 60, "INVOICE")
    c.setFont("Helvetica", 10)
    lines = [("Invoice number", "INV-2024-01187"), ("Invoice date", "December 3, 2024"), ("Due date", "January 2, 2025"),
             ("Customer ID", "CUST-55821")]
    y = h - 90
    for k, v in lines:
        c.drawString(50, y, k + ":"); c.drawString(160, y, v); y -= 14
    c.setFont("Helvetica-Bold", 10); c.drawString(350, h - 90, "Bill to")
    c.setFont("Helvetica", 10)
    y = h - 104
    for line in ["Dana Whitcombe", "Whitcombe Design Studio LLC", "2210 Alder Creek Rd, Suite 4", "Portland, OR 97209", "dana@whitcombe-design.example"]:
        c.drawString(350, y, line); y -= 13
    c.setFont("Helvetica-Bold", 10)
    y = h - 200
    for x, t in [(50, "Description"), (360, "Qty"), (420, "Rate"), (500, "Amount")]: c.drawString(x, y, t)
    c.setFont("Helvetica", 10)
    items = [("Brand identity workshop", "1", "$2,400.00", "$2,400.00"), ("Logo design revisions", "6", "$125.00", "$750.00"),
             ("Print-ready asset package", "1", "$480.00", "$480.00")]
    y -= 18
    for d, q, r, a in items:
        c.drawString(50, y, d); c.drawString(360, y, q); c.drawString(420, y, r); c.drawString(500, y, a); y -= 16
    y -= 10
    for k, v in [("Subtotal", "$3,630.00"), ("Sales tax (0%)", "$0.00"), ("Total due", "$3,630.00")]:
        c.drawString(420, y, k); c.drawString(500, y, v); y -= 14
    c.setFont("Helvetica", 9)
    c.drawString(50, 120, "Pay by bank transfer: Cascade Federal Bank, routing 125000105, account 7834011926.")
    c.drawString(50, 106, "International: IBAN DE89 3704 0044 0532 0130 00, BIC COBADEFFXXX. Questions: 503-555-0147.")
    c.save()


def word():
    from docx import Document
    d = Document()
    d.core_properties.author = "Priya Raman"
    d.core_properties.title = "Loan agreement - Ashcombe"
    d.add_heading("Loan offer", 1)
    d.add_paragraph("Mr Oliver Ashcombe")
    d.add_paragraph("14 Linden Grove")
    d.add_paragraph("Kingston upon Thames")
    d.add_paragraph("KT2 6QH")
    p = d.add_paragraph("Dear Oliver, we are pleased to offer you a loan of ")
    p.add_run("£12,500.00").bold = True
    p.add_run(" over 48 months at 6.9% APR. Monthly repayments of £298.47 will be collected from account 41823760, sort code 20-45-77.")
    d.add_paragraph("Please sign and return by 15 January 2025. Questions: priya.raman@northbridge-bank.example or 0161 496 0918.")
    t = d.add_table(rows=1, cols=3)
    t.rows[0].cells[0].text, t.rows[0].cells[1].text, t.rows[0].cells[2].text = "Payment date", "Amount", "Remaining"
    for row in [("15/02/2025", "£298.47", "£12,201.53"), ("15/03/2025", "£298.47", "£11,903.06")]:
        cells = t.add_row().cells
        for i, v in enumerate(row): cells[i].text = v
    d.add_paragraph("Priya Raman, Lending Officer, Northbridge Bank")
    d.save(os.path.join(OUT, "loan-letter.docx"))


def excel():
    from openpyxl import Workbook
    from datetime import date
    wb = Workbook()
    ws = wb.active
    ws.title = "Ledger"
    wb.properties.creator = "Marcus Feld"
    ws.append(["Date", "Customer", "Email", "IBAN", "Amount", "Paid"])
    rows = [(date(2024, 11, 4), "Helena Voss", "helena.voss@example-mail.de", "DE89 3704 0044 0532 0130 00", 1250.0, True),
            (date(2024, 11, 9), "Tomasz Wierzbicki", "t.wierzbicki@example-mail.pl", "PL61 1090 1014 0000 0712 1981 2874", 845.5, False),
            (date(2024, 11, 17), "Helena Voss", "helena.voss@example-mail.de", "DE89 3704 0044 0532 0130 00", 310.25, True)]
    for r in rows:
        ws.append(list(r))
    for cell in ws["A"][1:]:
        cell.number_format = "dd/mm/yyyy"
    ws["D6"] = "Total"
    ws["E6"] = "=SUM(E2:E4)"
    wb.save(os.path.join(OUT, "ledger.xlsx"))


if __name__ == "__main__":
    statement(); invoice(); word(); excel()
    print("written to", os.path.abspath(OUT))
