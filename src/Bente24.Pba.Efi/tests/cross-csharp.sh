#!/usr/bin/env bash
# Querprüfung: users.dat aus C# (Bente24.Shared PbaUsersFile/PbaHash) muss vom C-Parser der PBA akzeptiert
# und die Passwörter korrekt verifiziert werden. Benötigt mono (mcs) und einen Build von Bente24.Shared.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
DLL="$(ls "$ROOT"/src/Bente24.Shared/bin/*/net48/Bente24.Shared.dll | head -1)"
WORK="$(mktemp -d)"
cp "$DLL" "$(dirname "$DLL")/Newtonsoft.Json.dll" "$WORK/"
cat > "$WORK/Gen.cs" <<'CS'
using System; using System.IO; using System.Collections.Generic; using Bente24.Shared.Models;
class Gen { static void Main(string[] a) {
  var cfg = new AgentPbaConfig { Organization = "Homelab IT", Message = "Bitte anmelden – äöü", MaxFailedAttempts = 4,
    Users = new List<AgentPbaUser> { PbaHash.Create(@"AD\Y.Hack", "Yannick Hack", "Geheim!Üß2026", 60000),
                                     PbaHash.Create("admin@ad.local", "Admin", "Pa@€w0rd#", 2000) } };
  File.WriteAllBytes(a[0], PbaUsersFile.BuildBytes(cfg));
  Console.WriteLine("C#-Version " + PbaUsersFile.Version(cfg) + " / Datei " + PbaUsersFile.VersionOfFile(File.ReadAllBytes(a[0])));
}}
CS
(cd "$WORK" && mcs -nologo -r:Bente24.Shared.dll -r:System.Security.dll Gen.cs -out:Gen.exe && mono Gen.exe cs.dat)
make -C "$HERE/.." -s build/test_host
"$HERE/../build/test_host" "$WORK/cs.dat" 'AD\y.hack' 'Geheim!Üß2026' | tail -4
"$HERE/../build/test_host" "$WORK/cs.dat" 'ADMIN' 'Pa@€w0rd#' | tail -4
rm -rf "$WORK"
