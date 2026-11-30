#!/usr/bin/env python3
"""Szenarien für die Bibi PBA unter QEMU/OVMF (siehe qemu_driver.py)."""
import os, re, subprocess, sys, tempfile, time
sys.path.insert(0, os.path.dirname(__file__))
from qemu_driver import Vm

PBA, TESTAPP, OUT = sys.argv[1], sys.argv[2], sys.argv[3]
os.makedirs(OUT, exist_ok=True)
WORK = tempfile.mkdtemp(prefix="bibipba-")
HERE = os.path.dirname(os.path.abspath(__file__))
results = []

def check(cond, name):
    results.append((bool(cond), name))
    print(("OK   " if cond else "FAIL ") + name, flush=True)

def mkusers(path, *users, iterations=2000, maxfail=5, broken=False):
    args = [sys.executable, os.path.join(HERE, "mkusers.py"), path, "--iterations", str(iterations), "--maxfail", str(maxfail)]
    if broken: args.append("--broken")
    subprocess.run(args + list(users), check=True)
    return path

USER_Y = "y.hack:Yannick Hack:Geheim!Üß2026"
USER_ADMIN = "admin:Notfall-Admin:Pa@€w0rd#"
# Tastenfolgen nach US-Tastenposition (QEMU sendkey) – die PBA übersetzt nach deutscher Belegung
K_USER_Y = "z dot h a c k"                                         # DE: y.hack
K_PASS_Y = "shift-g e h e i m shift-1 shift-bracket_left minus 2 0 2 6"   # DE: Geheim!Üß2026
K_USER_ADMIN = "a d m i n"
K_PASS_ADMIN = "shift-p a ctrl-alt-q alt-e w 0 r d backslash"       # DE: Pa@€w0rd# (Strg+Alt bzw. Alt = AltGr; QEMU-ralt erreicht den OVMF-PS/2-Treiber nicht)

def pcr8(vm):
    m = re.search(r"TESTAPP: PCR8=([0-9a-f]{64}|[\w-]+)", vm.serial_text())
    return m.group(1) if m else None

# 1) Erfolgreiche Anmeldung (deutsche Belegung, Umlaute, ß)
u1 = mkusers(os.path.join(WORK, "u1.dat"), USER_Y, USER_ADMIN)
vars1 = os.path.join(WORK, "vars-persist.fd")
vm = Vm(WORK, PBA, TESTAPP, users=u1, vars_file=None, name="s1")
vars1 = vm.vars
ok = vm.wait_serial("BIBIPBA: Anmeldemaske bereit", 180)
check(ok, "1 Anmeldemaske erscheint")
time.sleep(1.5)
vm.shot(os.path.join(OUT, "pba-01-login.png"))
vm.keys(K_USER_Y); vm.keys("ret"); vm.keys(K_PASS_Y)
time.sleep(0.8)
vm.shot(os.path.join(OUT, "pba-02-eingabe.png"))
vm.keys("ret")
ok = vm.wait_serial("TESTAPP: Windows Boot Manager gestartet", 120)
check("BIBIPBA: Anmeldung erfolgreich" in vm.serial_text(), "1 Anmeldung y.hack / Geheim!Üß2026 (DE-Belegung) erfolgreich")
check(ok, "1 Bootmanager (Test) wird gestartet")
time.sleep(0.5)
try: vm.shot(os.path.join(OUT, "pba-03-bootmanager.png"))
except Exception: pass
vm.wait_exit(30); vm.close()

# 2) Benutzername vorbelegt (NVRAM BibiPbaLastUser) + AltGr-Zeichen (@ €) mit zweitem Benutzer
vm = Vm(WORK, PBA, TESTAPP, users=u1, vars_file=vars1, name="s2")
check(vm.wait_serial("BIBIPBA: Anmeldemaske bereit", 180), "2 Anmeldemaske erscheint")
time.sleep(1.5)
vm.shot(os.path.join(OUT, "pba-04-vorbelegt.png"))
vm.keys("tab esc")            # Benutzerfeld leeren
vm.keys(K_USER_ADMIN); vm.keys("tab"); vm.keys(K_PASS_ADMIN); vm.keys("ret")
ok = vm.wait_serial("TESTAPP: Windows Boot Manager gestartet", 120)
check(ok and "BIBIPBA: Anmeldung erfolgreich" in vm.serial_text(), "2 Anmeldung admin / Pa@€w0rd# (AltGr) erfolgreich")
vm.wait_exit(30); vm.close()

# 3) Falsches Passwort -> Fehlermeldung, Sperrzeit nach maxfail
u3 = mkusers(os.path.join(WORK, "u3.dat"), USER_Y, maxfail=2)
vm = Vm(WORK, PBA, TESTAPP, users=u3, name="s3")
vars3 = vm.vars
check(vm.wait_serial("BIBIPBA: Anmeldemaske bereit", 180), "3 Anmeldemaske erscheint")
time.sleep(1)
vm.keys(K_USER_Y); vm.keys("ret"); vm.keys("f a l s c h ret")
check(vm.wait_serial("BIBIPBA: Anmeldung fehlgeschlagen", 60), "3 falsches Passwort abgelehnt")
time.sleep(1)
vm.shot(os.path.join(OUT, "pba-05-fehler.png"))
vm.keys("n o c h m a l ret")
check(vm.wait_serial("BIBIPBA: Sperrzeit gestartet", 60), "3 Sperrzeit nach 2 Fehlversuchen")
time.sleep(2.5)
vm.shot(os.path.join(OUT, "pba-06-sperre.png"))
vm.keys(K_PASS_Y + " ret")     # während der Sperre ignoriert
time.sleep(2)
check("Anmeldung erfolgreich" not in vm.serial_text(), "3 Eingaben während der Sperre werden ignoriert")
vm.close()

# 4) Sperre übersteht Neustart (NVRAM BibiPbaFail)
vm = Vm(WORK, PBA, TESTAPP, users=u3, vars_file=vars3, name="s4")
check(vm.wait_serial("BIBIPBA: Sperrzeit aktiv (aus NVRAM)", 180), "4 Sperrzeit bleibt nach Neustart bestehen")
vm.close()

# 5) Benutzerdatei fehlt / beschädigt -> Hinweis, danach Weiterstart (fail to recovery)
vm = Vm(WORK, PBA, TESTAPP, users=None, name="s5")
check(vm.wait_serial("BIBIPBA: Benutzerdatei fehlt", 180), "5 fehlende Benutzerdatei erkannt")
time.sleep(2)
vm.shot(os.path.join(OUT, "pba-07-fehlt.png"))
check(vm.wait_serial("TESTAPP: Windows Boot Manager gestartet", 60), "5 nach Hinweis wird Windows gestartet")
vm.wait_exit(30); vm.close()
u5 = mkusers(os.path.join(WORK, "u5.dat"), USER_Y, broken=True)
vm = Vm(WORK, PBA, TESTAPP, users=u5, name="s5b")
check(vm.wait_serial("BIBIPBA: Benutzerdatei ungültig", 180), "5 beschädigte Benutzerdatei (ohne end) erkannt")
vm.keys("ret")
check(vm.wait_serial("TESTAPP: Windows Boot Manager gestartet", 60), "5 Enter überspringt den Countdown")
vm.wait_exit(30); vm.close()

# 6) TPM 2.0 (swtpm): Messung in PCR 8, 60000 Iterationen
u6 = mkusers(os.path.join(WORK, "u6.dat"), USER_Y, iterations=60000)
def tpm_run(users, tag, login=True):
    vm = Vm(WORK, PBA, TESTAPP, users=users, tpm=True, name="s6" + tag)
    if login:
        vm.wait_serial("BIBIPBA: Anmeldemaske bereit", 240)
        time.sleep(1)
        vm.keys(K_USER_Y); vm.keys("ret"); vm.keys(K_PASS_Y)
        t0 = time.time(); vm.keys("ret")
        vm.wait_serial("BIBIPBA: Anmeldung erfolgreich", 180)
        dt = time.time() - t0
    else:
        dt = 0
    vm.wait_serial("TESTAPP: PCR8=", 120)
    meas = re.search(r"PCR8-Messung Status=0x([0-9a-f]+)", vm.serial_text())
    val = pcr8(vm)
    vm.wait_exit(30); vm.close()
    return val, meas.group(1) if meas else None, dt
p_a, st_a, dt = tpm_run(u6, "a")
check(st_a == "0" * 16, "6 HashLogExtendEvent liefert EFI_SUCCESS")
check(p_a and re.fullmatch(r"[0-9a-f]{64}", p_a) and p_a != "0" * 64, "6 PCR 8 enthält Messung (%s…)" % (p_a or "")[:16])
print("     Anmeldung mit 60000 Iterationen (TCG, ohne KVM): %.1f s" % dt)
p_b, _, _ = tpm_run(u6, "b")
check(p_a == p_b, "6 gleiche Benutzerdatei -> gleicher PCR-8-Wert")
u6c = mkusers(os.path.join(WORK, "u6c.dat"), USER_Y, iterations=60000)   # anderes Salt
p_c, _, _ = tpm_run(u6c, "c")
check(p_c and p_c != p_a, "6 geänderte Benutzerdatei -> anderer PCR-8-Wert")
p_d, _, _ = tpm_run(None, "d", login=False)
check(p_d and p_d not in (p_a, p_c), "6 fehlende Benutzerdatei -> eigener PCR-8-Wert")

passed = sum(1 for r in results if r[0])
print("\n%d/%d Prüfungen bestanden, Bildschirmfotos in %s" % (passed, len(results), OUT))
sys.exit(0 if passed == len(results) else 1)
