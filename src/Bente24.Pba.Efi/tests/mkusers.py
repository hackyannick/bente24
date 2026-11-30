#!/usr/bin/env python3
"""Erzeugt eine users.dat im Bibi-PBA-Format (identisch zu PbaUsersFile.Build in C#).

Aufruf: mkusers.py <ausgabe> [--iterations N] [--maxfail N] [--broken] user:anzeige:passwort ...
"""
import argparse, hashlib, os, sys, unicodedata

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--iterations", type=int, default=1000)
    ap.add_argument("--maxfail", type=int, default=5)
    ap.add_argument("--org", default="Homelab IT")
    ap.add_argument("--msg", default="Bitte mit Ihrem Windows-Benutzernamen und Passwort anmelden.")
    ap.add_argument("--broken", action="store_true", help="ohne end-Zeile schreiben (beschädigt)")
    ap.add_argument("users", nargs="+")
    a = ap.parse_args()
    lines = ["BIBIPBA 1", "org=" + a.org, "msg=" + a.msg, "maxfail=%d" % a.maxfail]
    entries = []
    for spec in a.users:
        name, display, pw = spec.split(":", 2)
        salt = os.urandom(16)
        dk = hashlib.pbkdf2_hmac("sha256", unicodedata.normalize("NFC", pw).encode("utf-8"), salt, a.iterations, 32)
        entries.append((name.lower(), display, a.iterations, salt.hex(), dk.hex()))
    for e in sorted(entries):
        lines.append("user=%s\t%s\t%d\t%s\t%s" % e)
    if not a.broken:
        lines.append("end")
    with open(a.out, "wb") as f:
        f.write(("\n".join(lines) + "\n").encode("utf-8"))

if __name__ == "__main__":
    main()
