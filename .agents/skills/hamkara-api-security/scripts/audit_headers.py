#!/usr/bin/env python3
"""Review a saved response header block. This script makes no network requests."""

import argparse
import json
import re
import sys
from email.parser import Parser
from pathlib import Path


def hget(h, name):
    return h.get(name) if h else None

def audit(h, *, https, expect_same_origin):
    findings = []   # (severity, area, message)
    def add(sev, area, msg): findings.append({"severity": sev, "area": area, "message": msg})

    # Required headers
    if https:
        hsts = hget(h, "Strict-Transport-Security") or ""
        max_age = re.search(r"\bmax-age\s*=\s*(\d+)", hsts, re.I)
        if not max_age or int(max_age.group(1)) == 0:
            add("med", "headers", "HSTS missing or disabled; compare with the effective deployment policy")
    if (hget(h, "X-Content-Type-Options") or "").lower() != "nosniff":
        add("med", "headers", "Missing/incorrect X-Content-Type-Options: nosniff")
    csp = hget(h, "Content-Security-Policy")
    media_type = (hget(h, "Content-Type") or "").split(";", 1)[0].strip().lower()
    if not csp and media_type in {"text/html", "application/xhtml+xml"}:
        add("high", "headers", "Missing Content-Security-Policy on HTML")
    if csp:
        c = csp.lower()
        if "frame-ancestors" not in c and not hget(h, "X-Frame-Options"):
            add("med", "headers", "No clickjacking protection (frame-ancestors / X-Frame-Options)")
        script = re.search(r"script-src([^;]*)", c)
        d_src = re.search(r"default-src([^;]*)", c)
        sdir = (script.group(1) if script else (d_src.group(1) if d_src else ""))
        if "'unsafe-inline'" in sdir and "nonce-" not in sdir and "sha256-" not in sdir:
            add("high", "csp", "script policy allows 'unsafe-inline' without nonce/hash")
        if "'unsafe-eval'" in sdir: add("med", "csp", "script policy allows 'unsafe-eval'")
        if re.search(r"(^|\s)\*(\s|$)", sdir) or "http:" in sdir: add("high", "csp", "script policy uses wildcard or http:")
        if "object-src" not in c and "default-src 'none'" not in c: add("low", "csp", "object-src not restricted")
        if "base-uri" not in c: add("low", "csp", "base-uri not restricted")
        if "form-action" not in c: add("low", "csp", "form-action not restricted")
    # Info leaks
    server = hget(h, "Server") or ""
    if re.search(r"\d+\.\d+", server): add("med", "disclosure", f"Server header exposes version: {server}")
    for leak in ("X-Powered-By", "X-AspNet-Version", "X-AspNetMvc-Version", "X-Generator"):
        if hget(h, leak): add("med", "disclosure", f"{leak} header present")

    # CORS
    acao = hget(h, "Access-Control-Allow-Origin")
    if expect_same_origin and acao is not None:
        add("high", "cors", "Same-origin API response includes an allow-origin header")
    if acao == "*" and hget(h, "Access-Control-Allow-Credentials") == "true":
        add("high", "cors", "ACAO * with credentials")

    # Cookies
    raw = h.get_all("Set-Cookie") if hasattr(h, "get_all") else None
    for line in (raw or []):
        name = line.split("=", 1)[0].strip()
        attributes = {part.partition("=")[0].strip().lower(): part.partition("=")[2].strip() for part in line.split(";")[1:]}
        miss = [label for label in ("Secure", "HttpOnly", "SameSite") if label.lower() not in attributes]
        if miss: add("high" if "secure" in miss else "med", "cookies", f"Cookie '{name}' missing: {', '.join(miss)}")
        if name.startswith("__Host-") and ("domain" in attributes or attributes.get("path") != "/"):
            add("high", "cookies", f"{name}: __Host- cookies require Path=/ and forbid Domain")

    # Cache control
    cc = (hget(h, "Cache-Control") or "").lower()
    if hget(h, "Set-Cookie") and "no-store" not in cc and "private" not in cc:
        add("med", "cache", "Response sets cookies but lacks Cache-Control no-store/private")

    return findings


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("headers", type=Path, help="file containing one HTTP response header block")
    ap.add_argument("--https", action="store_true", help="the response was captured over HTTPS")
    ap.add_argument("--expect-same-origin", action="store_true", help="the response must have no CORS allow-origin header")
    ap.add_argument("--json", action="store_true")
    a = ap.parse_args()
    raw = a.headers.read_text(encoding="utf-8-sig").lstrip("\n")
    if raw.startswith("HTTP/"):
        raw = raw.partition("\n")[2]
    if not raw.strip():
        ap.error("the response header block is empty")
    headers = Parser().parsestr(raw, headersonly=True)
    if headers.defects or not headers.keys():
        ap.error("file does not contain a valid response header block")
    f = audit(headers, https=a.https, expect_same_origin=a.expect_same_origin)
    order = {"high": 0, "med": 1, "low": 2, "info": 3}
    f.sort(key=lambda x: order.get(x["severity"], 9))
    if a.json:
        print(json.dumps(f, indent=2))
    else:
        if not f: print("No issues found by this basic audit (not a guarantee of security).")
        for x in f: print(f"[{x['severity'].upper():4}] {x['area']:<11} {x['message']}")
    sys.exit(1 if any(x["severity"] == "high" for x in f) else 0)

if __name__ == "__main__":
    main()
