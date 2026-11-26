"""Run platform checks in a new, disposable local PostgreSQL cluster.

Build Kasa.Api first. PG_BIN selects PostgreSQL 17 server/client binaries.
DOTNET_BIN optionally selects the .NET 10 host. This runner never uses an
existing PostgreSQL cluster or a production connection string.
"""
import getpass
import os
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
os.chdir(ROOT)
pg_bin = Path(os.environ.get("PG_BIN", "/tmp/kassa-build-tools/usr/lib/postgresql/17/bin"))
dotnet = os.environ.get("DOTNET_BIN") or shutil.which("dotnet") or "/tmp/kassa-dotnet/dotnet"
for executable in ["initdb", "postgres", "psql", "pg_dump", "pg_restore"]:
    if not (pg_bin / executable).exists():
        raise RuntimeError("Set PG_BIN to PostgreSQL 17 binaries")

def free_port():
    with socket.socket() as connection:
        connection.bind(("127.0.0.1", 0))
        return connection.getsockname()[1]

with tempfile.TemporaryDirectory(prefix="kassa-platform-stand-") as temporary:
    work = Path(temporary)
    db_port, api_port = free_port(), free_port()
    env = {
        **os.environ,
        "Auth__DevelopmentKey": secrets.token_hex(32),
        "Auth__Audience": "kasa-smoke",
        "Auth__Authority": "kasa-local",
        "Auth__AdminAcr": "kasa-test-webauthn",
        "ASPNETCORE_ENVIRONMENT": "Development",
        "ASPNETCORE_URLS": f"http://127.0.0.1:{api_port}",
        "POS_TEST_URL": f"http://127.0.0.1:{api_port}",
        "ConnectionStrings__Pos": f"Host=127.0.0.1;Port={db_port};Database=kasa;Username=kasa_api",
        "RateLimiting__PermitLimit": "10000",
        "PGHOST": "127.0.0.1",
        "PGPORT": str(db_port),
        "PGUSER": getpass.getuser(),
        "PGDATABASE": "kasa",
        "PG_BIN": str(pg_bin),
    }
    # The managed test environment extracts Debian packages without root.
    unpacked = Path("/tmp/kassa-build-tools/usr/lib/x86_64-linux-gnu")
    if unpacked.exists():
        env["LD_LIBRARY_PATH"] = str(unpacked)
    postgres = identity = api = None
    psql = [str(pg_bin / "psql"), "-X", "-v", "ON_ERROR_STOP=1", "-At"]
    def sql(query, database="postgres"):
        return subprocess.check_output(psql + ["-d", database, "-c", query], env=env, text=True).strip()
    with open("/tmp/kassa-platform-postgres.log", "w") as pglog, open("/tmp/kassa-platform-http.log", "w") as apilog:
        try:
            subprocess.run([str(pg_bin / "initdb"), "-D", str(work / "data"),
                "-A", "trust", "--no-locale", "-E", "UTF8"], env=env, check=True, stdout=subprocess.DEVNULL)
            postgres = subprocess.Popen([str(pg_bin / "postgres"), "-D", str(work / "data"),
                "-h", "127.0.0.1", "-p", str(db_port), "-k", ""], env=env, stdout=pglog, stderr=pglog)
            for _ in range(80):
                try:
                    if sql("SHOW data_directory") == str(work / "data"):
                        break
                except subprocess.CalledProcessError:
                    time.sleep(.1)
            else:
                raise RuntimeError("Isolated PostgreSQL cluster failed to start")
            sql("CREATE DATABASE kasa")
            sql("CREATE ROLE kasa_api LOGIN")
            for migration in sorted(Path("db").glob("[0-9][0-9][0-9]_*.sql")):
                subprocess.run(psql + ["-d", "kasa", "-f", str(migration)], env=env,
                    check=True, stdout=subprocess.DEVNULL)
            sql("""GRANT USAGE ON SCHEMA public TO kasa_api;
                GRANT SELECT ON registers,stores,staff,staff_stores,cashier_registers,products,store_prices,stock_lots,shifts,sales,sale_lines TO kasa_api;
                GRANT INSERT ON shifts,sales,sale_lines,audit_events TO kasa_api;
                GRANT UPDATE(closed_at,counted_cash) ON shifts TO kasa_api;
                GRANT UPDATE(quantity) ON stock_lots TO kasa_api;
                GRANT USAGE ON SEQUENCE audit_events_id_seq TO kasa_api;""", "kasa")
            private, public = work / "key.pem", work / "key.pub"
            subprocess.run(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048",
                "-out", str(private)], check=True, stderr=subprocess.DEVNULL)
            subprocess.run(["openssl", "pkey", "-in", str(private), "-pubout", "-out", str(public)],
                check=True, stderr=subprocess.DEVNULL)
            env["Platform__ReleaseSignerKeys__fixture"] = public.read_text()
            env["Platform__ReleaseDirectory"] = str(work / "releases")
            env["KASSA_TEST_SIGNING_KEY"] = str(private)
            portfile = work / "keycloak-port"
            identity = subprocess.Popen([sys.executable, "tests/keycloak_admin_stub.py", str(portfile)],
                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            for _ in range(80):
                if portfile.exists() and portfile.stat().st_size:
                    break
                time.sleep(.05)
            env.update({
                "IdentityProvisioning__Enabled": "true",
                "IdentityProvisioning__BaseUrl": "http://127.0.0.1:" + portfile.read_text().strip() + "/auth/",
                "IdentityProvisioning__Realm": "kasa",
                "IdentityProvisioning__ClientId": "kasa-platform-provisioner",
                "IdentityProvisioning__ClientSecret": secrets.token_hex(32),
            })
            api = subprocess.Popen([dotnet, "src/Kasa.Api/bin/Debug/net10.0/Kasa.Api.dll"],
                env=env, stdout=apilog, stderr=apilog)
            for _ in range(80):
                try:
                    urllib.request.urlopen(env["ASPNETCORE_URLS"] + "/health/live", timeout=1)
                    break
                except OSError:
                    time.sleep(.25)
            else:
                raise RuntimeError("Stand API failed to start")
            subprocess.run([sys.executable, "tests/platform_operations.py"], env=env, check=True)
        finally:
            for process in [api, identity, postgres]:
                if process:
                    process.terminate()
                    try:
                        process.wait(timeout=15)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait()
