"""Kiểm tra website Debug/Development đang chạy tại URL đã cho."""
import sys
from datetime import datetime, timedelta, timezone
from html import unescape
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import urlopen

base = sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:5080"
tomorrow = datetime.now(timezone(timedelta(hours=7))).date() + timedelta(days=1)
criteria = dict(specialtyId=1, day=tomorrow.isoformat(), preferredTime="09:00")

def check(label, query, status, expected):
    url = base.rstrip("/") + "/" + ("?" + urlencode(query) if query else "")
    try:
        response = urlopen(url, timeout=5)
    except HTTPError as error:
        response = error
    with response:
        html = unescape(response.read().decode()).casefold()
        if response.status != status or expected.casefold() not in html:
            raise AssertionError(f"{label}: HTTP {response.status}, expected {status} and {expected!r}")
    print(f"PASS {label} (HTTP {status})")

check("Trang chủ", {}, 200, "preferredTime")
check("Tìm ngày mai", criteria, 200, "09:00")
check("Ngày không hợp lệ", {**criteria, "day": "2026-02-31"}, 400, "ngày")
check("Bác sĩ không hợp lệ", {**criteria, "doctorId": "999999"}, 400, "bác sĩ")
