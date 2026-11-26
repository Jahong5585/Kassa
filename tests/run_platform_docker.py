"""Cross-platform isolated platform stand using a disposable PostgreSQL 17 container."""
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
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
os.chdir(ROOT)
dotnet = os.environ.get("DOTNET_BIN") or shutil.which("dotnet")
if not dotnet:
    raise RuntimeError("Set DOTNET_BIN to the .NET 10 host")
openssl = os.environ.get("OPENSSL_BIN") or shutil.which("openssl")
if not openssl:
    candidates = [Path(r"C:\Program Files\Git\usr\bin\openssl.exe"), Path(r"C:\Program Files\Git\mingw64\bin\openssl.exe")]
    openssl = next((str(p) for p in candidates if p.exists()), None)
if not openssl:
    raise RuntimeError("Set OPENSSL_BIN")

def free_port():
    with socket.socket() as connection:
        connection.bind(("127.0.0.1", 0))
        return connection.getsockname()[1]

def docker_sql(container, query, database="kasa"):
    return subprocess.check_output(["docker","exec","-i",container,"psql","-X","-v","ON_ERROR_STOP=1","-At",
        "-U","postgres","-d",database,"-c",query], text=True).strip()

def apply_migration(container, database, migration, check=True):
    return subprocess.run(["docker","exec","-i",container,"psql","-X","-v","ON_ERROR_STOP=1","-U","postgres","-d",database],
        input=migration.read_bytes(), check=check, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

with tempfile.TemporaryDirectory(prefix="kassa-platform-stand-") as temporary:
    work = Path(temporary)
    db_port, api_port = free_port(), free_port()
    container = "kassa-platform-stand-" + uuid.uuid4().hex[:12]
    owner_password, app_password = secrets.token_urlsafe(32), secrets.token_urlsafe(32)
    env = {**os.environ,
        "Auth__DevelopmentKey": secrets.token_hex(32), "Auth__Audience": "kasa-smoke",
        "Auth__Authority": "kasa-local", "Auth__AdminAcr": "kasa-test-webauthn",
        "ASPNETCORE_ENVIRONMENT": "Development", "ASPNETCORE_URLS": f"http://127.0.0.1:{api_port}",
        "POS_TEST_URL": f"http://127.0.0.1:{api_port}", "PG_DOCKER_CONTAINER": container,
        "ConnectionStrings__Pos": f"Host=127.0.0.1;Port={db_port};Database=kasa;Username=kasa_api;Password={app_password}",
        "RateLimiting__PermitLimit": "10000", "DOTNET_BIN": dotnet, "OPENSSL_BIN": openssl,
        "Cors__AllowedOrigins__0": "http://127.0.0.1:4173", "Platform__Monitoring__ScanIntervalSeconds": "3600"}
    api = identity = None
    try:
        subprocess.run(["docker","run","--rm","-d","--name",container,"-e",f"POSTGRES_PASSWORD={owner_password}",
            "-e","POSTGRES_DB=kasa","-p",f"127.0.0.1:{db_port}:5432","postgres:17"], check=True,
            stdout=subprocess.DEVNULL)
        for _ in range(600):
            ready = subprocess.run(["docker","exec",container,"psql","-X","-At","-U","postgres","-d","postgres",
                "-c","SELECT 1 FROM pg_database WHERE datname='kasa'"], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                text=True)
            if ready.returncode == 0 and ready.stdout.strip() == "1": break
            time.sleep(.5)
        else: raise RuntimeError("Disposable PostgreSQL failed to start")
        docker_sql(container, f"CREATE ROLE kasa_api LOGIN PASSWORD '{app_password}'")
        migrations = sorted(Path("db").glob("[0-9][0-9][0-9]_*.sql"))
        for migration in migrations:
            apply_migration(container, "kasa", migration)
        docker_sql(container, """GRANT USAGE ON SCHEMA public TO kasa_api;
          GRANT SELECT ON registers,stores,staff,staff_stores,cashier_registers,products,store_prices,stock_lots,shifts,sales,sale_lines TO kasa_api;
          GRANT INSERT ON shifts,sales,sale_lines,audit_events TO kasa_api;
          GRANT UPDATE(closed_at,counted_cash) ON shifts TO kasa_api;
          GRANT UPDATE(quantity) ON stock_lots TO kasa_api;
          GRANT USAGE ON SEQUENCE audit_events_id_seq TO kasa_api;""")
        if os.environ.get("KASSA_SKIP_DUPLICATE_PREFLIGHT") != "1":
            docker_sql(container, "CREATE DATABASE kasa_platform_duplicate_preflight", "postgres")
            for migration in migrations:
                if migration.name.startswith("049_"): break
                apply_migration(container, "kasa_platform_duplicate_preflight", migration)
            duplicate_seed = """
          INSERT INTO organizations(id,name,is_test) VALUES('00000000-0000-0000-0000-00000000d001','Duplicate fixture',true);
          INSERT INTO stores(org_id,id,name,is_test) VALUES('00000000-0000-0000-0000-00000000d001','00000000-0000-0000-0000-00000000d002','Duplicate store',true);
          INSERT INTO registers(org_id,store_id,id,name,key_digest) VALUES('00000000-0000-0000-0000-00000000d001','00000000-0000-0000-0000-00000000d002','00000000-0000-0000-0000-00000000d003','Duplicate register',sha256('duplicate'));
          INSERT INTO staff(org_id,id,subject,role,identity_kind) VALUES('00000000-0000-0000-0000-00000000d001','00000000-0000-0000-0000-00000000d004','duplicate-owner','admin','oidc');
          INSERT INTO register_device_bindings(id,org_id,store_id,register_id,device_id,device_name,token_digest,host_issuer,host_subject,created_by)
          VALUES
          ('00000000-0000-0000-0000-00000000d011','00000000-0000-0000-0000-00000000d001','00000000-0000-0000-0000-00000000d002','00000000-0000-0000-0000-00000000d003','00000000-0000-0000-0000-00000000d021','Device A',sha256('device-a'),'fixture','owner','00000000-0000-0000-0000-00000000d004'),
          ('00000000-0000-0000-0000-00000000d012','00000000-0000-0000-0000-00000000d001','00000000-0000-0000-0000-00000000d002','00000000-0000-0000-0000-00000000d003','00000000-0000-0000-0000-00000000d022','Device B',sha256('device-b'),'fixture','owner','00000000-0000-0000-0000-00000000d004');
          """
            docker_sql(container, duplicate_seed, "kasa_platform_duplicate_preflight")
            migration_049 = next(item for item in migrations if item.name.startswith("049_"))
            rejected = apply_migration(container, "kasa_platform_duplicate_preflight", migration_049, check=False)
            if rejected.returncode == 0 or docker_sql(container,
                "SELECT to_regclass('public.platform_team_roles') IS NULL AND (SELECT count(*) FROM register_device_bindings WHERE revoked_at IS NULL)=2",
                "kasa_platform_duplicate_preflight") != "t":
                raise RuntimeError("Migration 049 duplicate-binding preflight did not fail atomically")
            print("PASS Migration 049 refuses duplicate live bindings without choosing a winner", flush=True)
            docker_sql(container, "DROP DATABASE kasa_platform_duplicate_preflight", "postgres")
        private, public = work / "key.pem", work / "key.pub"
        subprocess.run([openssl,"genpkey","-algorithm","RSA","-pkeyopt","rsa_keygen_bits:2048","-out",str(private)],
            check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        subprocess.run([openssl,"pkey","-in",str(private),"-pubout","-out",str(public)], check=True,
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        env["Platform__ReleaseSignerKeys__fixture"] = public.read_text()
        env["Platform__ReleaseDirectory"] = str(work / "releases")
        env["KASSA_TEST_SIGNING_KEY"] = str(private)
        portfile = work / "keycloak-port"
        identity = subprocess.Popen([sys.executable,"tests/keycloak_admin_stub.py",str(portfile)],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(80):
            if portfile.exists() and portfile.stat().st_size: break
            time.sleep(.05)
        env.update({"IdentityProvisioning__Enabled":"true",
            "IdentityProvisioning__BaseUrl":"http://127.0.0.1:"+portfile.read_text().strip()+"/auth/",
            "IdentityProvisioning__Realm":"kasa","IdentityProvisioning__ClientId":"kasa-platform-provisioner",
            "IdentityProvisioning__ClientSecret":secrets.token_hex(32)})
        with open(work/"api.log","w") as api_log:
            api = subprocess.Popen([dotnet,"src/Kasa.Api/bin/Debug/net10.0/Kasa.Api.dll"],env=env,stdout=api_log,stderr=api_log)
            for _ in range(120):
                try:
                    urllib.request.urlopen(env["ASPNETCORE_URLS"]+"/health/live",timeout=1)
                    break
                except OSError: time.sleep(.25)
            else:
                api_log.flush()
                raise RuntimeError("Stand API failed to start: "+(work/"api.log").read_text()[-2000:])
            subprocess.run([sys.executable,"tests/platform_operations.py"],env=env,check=True)
    finally:
        for process in [api, identity]:
            if process:
                process.terminate()
                try: process.wait(timeout=15)
                except subprocess.TimeoutExpired: process.kill(); process.wait()
        subprocess.run(["docker","rm","-f",container],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
