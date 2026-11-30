#!/usr/bin/env python3
"""QEMU/OVMF-Testtreiber für die Bibi PBA.

Baut eine EFI-Systempartition (Verzeichnis, als vvfat eingebunden), startet OVMF (optional mit swtpm/TPM 2.0),
tippt über den QEMU-Monitor (sendkey) und erstellt Bildschirmfotos (screendump). Ergebnisprüfung über die
serielle Ausgabe (PBA- und Test-Bootmanager schreiben Markerzeilen).
"""
import os, shutil, socket, subprocess, sys, tempfile, time

OVMF_CODE = "/usr/share/OVMF/OVMF_CODE_4M.fd"
OVMF_VARS = "/usr/share/OVMF/OVMF_VARS_4M.fd"


class Vm:
    def __init__(self, work, pba, testapp, users=None, vars_file=None, tpm=False, name="vm"):
        self.work, self.name = work, name
        self.esp = os.path.join(work, name + "-esp")
        shutil.rmtree(self.esp, ignore_errors=True)
        for d in ("EFI/BOOT", "EFI/Bibi", "EFI/Microsoft/Boot"):
            os.makedirs(os.path.join(self.esp, d), exist_ok=True)
        shutil.copy(pba, os.path.join(self.esp, "EFI/BOOT/BOOTX64.EFI"))
        shutil.copy(pba, os.path.join(self.esp, "EFI/Bibi/BibiPBA.efi"))
        shutil.copy(testapp, os.path.join(self.esp, "EFI/Microsoft/Boot/bootmgfw.efi"))
        if users:
            shutil.copy(users, os.path.join(self.esp, "EFI/Bibi/users.dat"))
        self.vars = vars_file or os.path.join(work, name + "-vars.fd")
        if not os.path.exists(self.vars):
            shutil.copy(OVMF_VARS, self.vars)
        self.mon = os.path.join(work, name + "-mon.sock")
        self.serial = os.path.join(work, name + "-serial.log")
        if os.path.exists(self.serial): os.remove(self.serial)
        self.tpm_proc = None
        args = ["qemu-system-x86_64", "-machine", "q35", "-m", "512", "-smp", "1",
                "-drive", "if=pflash,format=raw,readonly=on,file=" + OVMF_CODE,
                "-drive", "if=pflash,format=raw,file=" + self.vars,
                "-drive", "file=fat:rw:" + self.esp + ",format=raw,if=virtio",
                "-vga", "std", "-display", "none", "-nic", "none", "-no-reboot",
                "-monitor", "unix:%s,server,nowait" % self.mon,
                "-serial", "file:" + self.serial]
        if tpm:
            tdir = os.path.join(work, name + "-tpm")
            shutil.rmtree(tdir, ignore_errors=True); os.makedirs(tdir)
            sock = os.path.join(tdir, "swtpm.sock")
            self.tpm_proc = subprocess.Popen(["swtpm", "socket", "--tpmstate", "dir=" + tdir, "--tpm2",
                                              "--ctrl", "type=unixio,path=" + sock, "--flags", "startup-clear"],
                                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for _ in range(50):
                if os.path.exists(sock): break
                time.sleep(0.1)
            args += ["-chardev", "socket,id=chrtpm,path=" + sock, "-tpmdev", "emulator,id=tpm0,chardev=chrtpm",
                     "-device", "tpm-tis,tpmdev=tpm0"]
        self.errlog = open(os.path.join(work, name + "-qemu.log"), "wb")
        self.proc = subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=self.errlog)
        print("  [%s] QEMU gestartet%s" % (name, " mit swtpm" if tpm else ""), flush=True)
        for _ in range(100):
            if os.path.exists(self.mon): break
            time.sleep(0.1)
        self.s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self.s.connect(self.mon)
        self.s.settimeout(2)
        self._drain()

    def _drain(self):
        # Monitor-Ausgaben verwerfen; kurzer Timeout, damit jedes sendkey nicht auf den Socket-Timeout wartet
        self.s.settimeout(0.2)
        try:
            while self.s.recv(65536): pass
        except Exception:
            pass
        finally:
            self.s.settimeout(2)

    def cmd(self, c):
        self.s.sendall((c + "\n").encode())
        time.sleep(0.05)
        self._drain()

    def keys(self, tokens, delay=0.15):
        for t in tokens.split():
            self.cmd("sendkey " + t)
            time.sleep(delay)

    def shot(self, png):
        ppm = png[:-4] + ".ppm"
        self.cmd("screendump " + ppm)
        for _ in range(50):
            if os.path.exists(ppm) and os.path.getsize(ppm) > 1000: break
            time.sleep(0.1)
        time.sleep(0.3)
        subprocess.run(["convert", ppm, png], check=True)
        os.remove(ppm)
        return png

    def serial_text(self):
        try:
            with open(self.serial, "rb") as f:
                return f.read().decode("utf-8", "replace")
        except FileNotFoundError:
            return ""

    def wait_serial(self, marker, timeout=120):
        end = time.time() + timeout
        while time.time() < end:
            if marker in self.serial_text(): return True
            if self.proc.poll() is not None: return marker in self.serial_text()
            time.sleep(0.25)
        return False

    def wait_exit(self, timeout=60):
        try:
            self.proc.wait(timeout)
            return True
        except subprocess.TimeoutExpired:
            return False

    def close(self):
        try: self.cmd("quit")
        except Exception: pass
        try: self.proc.wait(5)
        except Exception: self.proc.kill()
        try: self.s.close()
        except Exception: pass
        try: self.errlog.close()
        except Exception: pass
        if self.tpm_proc:
            self.tpm_proc.terminate()
            try: self.tpm_proc.wait(5)
            except Exception: self.tpm_proc.kill()
