#!/usr/bin/python3 -I
"""OpenSSH AuthorizedKeysCommand. Install root-owned, run as MineCraft."""
import os
import pwd
import re
import sqlite3
import sys
from pathlib import Path

if len(sys.argv) == 3 and sys.argv[1] == "ssh-ed25519" and re.fullmatch(r"[A-Za-z0-9+/]{68}", sys.argv[2]):
    db = Path(pwd.getpwuid(os.geteuid()).pw_dir) / "invites.sqlite3"
    with sqlite3.connect(db.as_uri() + "?mode=ro", uri=True) as conn:
        allowed = conn.execute(
            "SELECT 1 FROM transport_keys k JOIN invites i ON i.token=k.token "
            "WHERE k.pub=? AND i.active=1 LIMIT 1", (sys.argv[2],)
        ).fetchone()
    if allowed:
        print('restrict,port-forwarding,permitopen="127.0.0.1:25565" ssh-ed25519 ' + sys.argv[2])
