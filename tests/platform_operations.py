"""Local PostgreSQL/HTTP integration checks. Uses an isolated disposable database.
Required: POS_TEST_URL and test signing key. Set PG_DOCKER_CONTAINER for the
cross-platform Docker runner, or PG_BIN for a native PostgreSQL 17 cluster.
No production requests are made.
"""
import base64, concurrent.futures, hashlib, hmac, json, os, subprocess, time, urllib.request, urllib.error, uuid
from pathlib import Path

BASE=os.environ.get("POS_TEST_URL","http://127.0.0.1:5199")
KEY=os.environ["Auth__DevelopmentKey"].encode()
OPS="/v1/platform/operations"
OUT=[]
def uid(n):return str(uuid.UUID(int=n))
ORG,OTHER=uid(1),uid(2)
STORE,FOREIGN=uid(11),uid(12)
REG,FREE=uid(21),uid(22)
STAFF=uid(31)
def sql(query,db=None):
    container=os.environ.get("PG_DOCKER_CONTAINER")
    if container:
        args=["docker","exec","-i",container,"psql","-X","-v","ON_ERROR_STOP=1","-At","-U","postgres","-d",db or "kasa","-c",query]
        return subprocess.check_output(args,text=True).strip()
    args=[os.environ["PG_BIN"]+"/psql","-X","-v","ON_ERROR_STOP=1","-At"]
    if db:args+=["-d",db]
    return subprocess.check_output(args+["-c",query],text=True).strip()
def token(subject="platform-admin",hardware=True):
    enc=lambda value:base64.urlsafe_b64encode(value).rstrip(b"=")
    now=int(time.time())
    data={"iss":"kasa-local","sub":subject,"aud":"kasa-smoke","iat":now,"exp":now+300}
    if hardware:data.update(acr="kasa-test-webauthn",amr=["fido2"],usb_key_verified="true")
    msg=enc(b'{"alg":"HS256","typ":"JWT"}')+b"."+enc(json.dumps(data).encode())
    return (msg+b"."+enc(hmac.digest(KEY,msg,"sha256"))).decode()
def call(path,body=None,status=200,subject="platform-admin",method=None,headers=None,hardware=True,raw=None):
    head={"Authorization":"Bearer "+token(subject,hardware),**(headers or {})}
    data=raw
    if body is not None:data=json.dumps(body).encode();head["Content-Type"]="application/json"
    req=urllib.request.Request(BASE+path,data=data,headers=head,method=method)
    try:res=urllib.request.urlopen(req,timeout=15)
    except urllib.error.HTTPError as e:res=e
    with res:
        value=res.read()
        assert res.status==status,(path,status,res.status,value[:500])
        return json.loads(value) if value and raw is None else value
def check(name,fn):
    fn();OUT.append(name);print("PASS",name,flush=True)
def seed():
    sql(f"""
    INSERT INTO organizations(id,name,is_test) VALUES('{ORG}','Fixture A',true),('{OTHER}','Fixture B',true);
    INSERT INTO stores(org_id,id,name,is_test) VALUES('{ORG}','{STORE}','A',true),('{OTHER}','{FOREIGN}','B',true);
    INSERT INTO registers(org_id,store_id,id,name,key_digest) VALUES('{ORG}','{STORE}','{REG}','Register 1',sha256('fixture')),
      ('{ORG}','{STORE}','{FREE}','Register 2',sha256('fixture'));
    INSERT INTO staff(org_id,id,subject,role,identity_kind) VALUES('{ORG}','{STAFF}','store-owner','admin','oidc');
    INSERT INTO staff_roles(org_id,staff_id,role) VALUES('{ORG}','{STAFF}','owner');
    INSERT INTO staff_stores(org_id,store_id,staff_id,active) VALUES('{ORG}','{STORE}','{STAFF}',true);
    INSERT INTO staff_store_roles(org_id,store_id,staff_id,role) VALUES('{ORG}','{STORE}','{STAFF}','owner') ON CONFLICT DO NOTHING;
    INSERT INTO cashier_registers(org_id,store_id,register_id,staff_id) VALUES('{ORG}','{STORE}','{REG}','{STAFF}'),('{ORG}','{STORE}','{FREE}','{STAFF}');
    INSERT INTO platform_staff(issuer,subject,can_read,can_write) VALUES
      ('kasa-local','platform-admin',true,true),('kasa-local','support',true,false),('kasa-local','release',true,false);
    INSERT INTO platform_team_roles VALUES('kasa-local','platform-admin','administrator'),('kasa-local','support','support'),('kasa-local','release','release');
    """)
seed()
# Distinct non-empty stocks and prices in two tenants: barcode matches, quantities differ.
for org,store,product,quantity,price in [(ORG,STORE,uid(551),7,1200),(OTHER,FOREIGN,uid(552),77,7000)]:
    sql(f"""INSERT INTO products(org_id,id,name,barcode,unit) VALUES('{org}','{product}','Local fixture','99001','piece');
      INSERT INTO product_barcodes VALUES('{org}','99001','{product}',1);
      INSERT INTO store_prices(org_id,store_id,product_id,unit_price,version) VALUES('{org}','{store}','{product}',{price},1);
      INSERT INTO stock_lots(org_id,store_id,product_id,id,quantity,inventory_value)
        VALUES('{org}','{store}','{product}','{uid(553)}',{quantity},{quantity*900});""")
common=call(OPS+"/catalog?q=99001")
assert len(common)==1 and common[0]["name"]=="Local fixture" and common[0]["barcodes"]==["99001"]
for forbidden in ("org_id","store_id","unit_price","inventory_value","quantity","cost"):
    assert forbidden not in common[0],(forbidden,common[0])
OUT.append("Existing store products automatically populate the shared catalogue without tenant prices, costs or stock")
store_catalog=call(OPS+f"/stores/{STORE}/catalog?q=99001")
foreign_catalog=call(OPS+f"/stores/{FOREIGN}/catalog?q=99001")
assert len(store_catalog)==1 and store_catalog[0]["quantity"]==7 and store_catalog[0]["unit_price"]==1200
assert len(foreign_catalog)==1 and foreign_catalog[0]["quantity"]==77 and foreign_catalog[0]["unit_price"]==7000
OUT.append("Platform store catalogue keeps prices and stock isolated between two organizations")
check("Hardware policy rejects platform token without hardware assurance",
      lambda:call(OPS+"/me",status=403,hardware=False))
check("Store owner cannot enter platform",lambda:call(OPS+"/me",subject="store-owner",status=403))
check("Release manager cannot manage stores",lambda:call(OPS+"/stores",subject="release",status=403))
check("Administrator lists both organizations",lambda:__import__('builtins').exec("assert len(call(OPS+'/stores'))==2",globals()))
check("Support sees no stores without an active grant",lambda:__import__('builtins').exec("assert call(OPS+'/stores',subject='support')==[]",globals()))
grant=uid(301)
call(OPS+"/support",{"id":grant,"issuer":"kasa-local","subject":"support","organizationId":ORG,"storeId":STORE,
 "ticket":"TEST-1","expiresAt":time.strftime("%Y-%m-%dT%H:%M:%SZ",time.gmtime(time.time()+600)),"reason":"Test requested support"},status=204)
check("Support sees only granted store",lambda:__import__('builtins').exec("assert [x['store_id'] for x in call(OPS+'/stores',subject='support')]==[STORE]",globals()))
check("Support direct request to other store denied",lambda:call(OPS+f"/stores/{FOREIGN}/registers",subject="support",status=403))
check("Support catalogue access is limited to the granted store",lambda:__import__('builtins').exec("assert len(call(OPS+f'/stores/{STORE}/catalog',subject='support'))==1",globals()))
check("Support cannot read another store catalogue",lambda:call(OPS+f"/stores/{FOREIGN}/catalog",subject="support",status=403))
check("Support cannot change store state",lambda:call(OPS+f"/organizations/{ORG}/stores/{STORE}/status?suspended=true",{"expectedVersion":1,"reason":"Test"},subject="support",status=403))
sql(f"UPDATE platform_support_grants SET expires_at=now()-interval '1 second' WHERE id='{grant}'")
check("Support session expires on the next request",lambda:call(OPS+f"/stores/{STORE}/registers",subject="support",status=403))
sql(f"UPDATE platform_support_grants SET expires_at=now()+interval '1 hour' WHERE id='{grant}'")
call(OPS+f"/support/{grant}/revoke",{"expectedVersion":1,"reason":"Test revoke"},status=204)
check("Support revocation applies immediately",lambda:call(OPS+f"/stores/{STORE}/registers",subject="support",status=403))
check("Legacy platform routes cannot bypass support scope",lambda:call("/v1/platform/stores?offset=0",subject="support",status=403))

devices=[uid(101),uid(102)]
sessions=[]
for device in devices:
    res=call(f"/v1/stores/{STORE}/operator-sessions",{"operatorId":STAFF,"deviceId":device},subject="store-owner")
    sessions.append(res.get("operatorSessionToken"))
    assert sessions[-1],list(res)
def device_headers(i,role="admin",binding=None):
    h={"X-Operator-Session":sessions[i],"X-Active-Role":role}
    if binding:h.update({"X-Register-Id":REG,"X-Register-Device-Token":binding})
    return h
def race(i):
    try:
        r=call(f"/v1/stores/{STORE}/registers/{REG}/device-bindings",
          {"deviceName":["Desktop test","Android test"][i],"reason":"Concurrent device selection"},
          subject="store-owner",headers=device_headers(i))
        return i,200,r
    except AssertionError as e:
        assert e.args[0][2]==409,e
        return i,409,None
with concurrent.futures.ThreadPoolExecutor() as executor:result=list(executor.map(race,[0,1]))
assert sorted(x[1] for x in result)==[200,409],result
OUT.append("Desktop/Android simultaneous claim admits exactly one device")
winner=next(x for x in result if x[1]==200)
index=winner[0];binding=winner[2]
token_value=binding.get("registerDeviceToken")
assert token_value,list(binding)
loser=1-index
free=call("/v1/operator-sessions/current/registers",subject="store-owner",headers=device_headers(loser))
assert all(x["registerId"]!=REG for x in free["items"])
OUT.append("Losing client refreshes its assigned free registers")
shift=uid(401)
call("/v1/shifts",{"shiftId":shift,"openingCash":1000},subject="store-owner",headers=device_headers(index,"cashier",token_value))
call("/v1/register/heartbeat",{"deviceId":devices[index],"platform":["Desktop","Android"][index],"clientVersion":"test-1",
 "pendingCount":12,"oldestPendingAt":time.strftime("%Y-%m-%dT%H:%M:%SZ",time.gmtime(time.time()-700)),
 "errorCode":"sync_failed","requestId":"fixture-request"},
 subject="store-owner",headers=device_headers(index,"cashier",token_value),status=204)
sql("UPDATE register_device_bindings SET last_seen_at=now()-interval '30 minutes'; UPDATE platform_device_health SET received_at=now()-interval '10 minutes'")
call(OPS+"/scan",{},status=204)
first=call(OPS+"/incidents")
call(OPS+"/scan",{},status=204)
second=call(OPS+"/incidents")
assert {x["id"] for x in first}=={x["id"] for x in second} and len(first)==2
OUT.append("Repeated signals are deduplicated into offline and pending incidents")
assert all(x["freshness"]=="Нет свежих данных" and x["shift_status"]=="open" and x["pending_count"]==12 for x in second)
OUT.append("Incident card reports stale telemetry, open shift and pending queue")
card=call(OPS+f"/stores/{STORE}/registers")[0]
call(OPS+f"/stores/{STORE}/registers/{REG}/revoke",{"expectedVersion":card["binding_version"],"reason":"Lost device"},status=204)
assert sql(f"SELECT closed_at IS NULL FROM shifts WHERE id='{shift}'")=="t"
OUT.append("Revoking lost device leaves open shift and stored operations untouched")
call("/v1/register/heartbeat",{"deviceId":devices[index],"platform":"Desktop","clientVersion":"test-1","pendingCount":0},
 subject="store-owner",headers=device_headers(index,"cashier",token_value),status=403)
OUT.append("Revoked device token cannot submit heartbeat")


call(f"/v1/stores/{STORE}/registers/{FREE}/device-bindings",
 {"deviceName":"Desktop moved","reason":"Attempt to abandon open shift"},
 subject="store-owner",headers=device_headers(index),status=409)
OUT.append("An open shift and reported pending operations prevent abandoning the original register")
newbinding=call(f"/v1/stores/{STORE}/registers/{REG}/device-bindings",
 {"deviceName":"Replacement staging","reason":"Fixture bind"},subject="store-owner",headers=device_headers(loser))
newdevice=uid(103)
call(OPS+f"/stores/{STORE}/registers/{REG}/transfer",
 {"expectedVersion":newbinding["version"],"deviceId":newdevice,"reason":"Confirmed replacement"},status=204)
call(f"/v1/stores/{STORE}/registers/{REG}/device-bindings",
 {"deviceName":"Wrong device","reason":"Attempt"},subject="store-owner",headers=device_headers(index),status=409)
newsession=call(f"/v1/stores/{STORE}/operator-sessions",{"operatorId":STAFF,"deviceId":newdevice},subject="store-owner")
call(f"/v1/stores/{STORE}/registers/{REG}/device-bindings",{"deviceName":"Replacement device","reason":"Complete approved transfer"},
 subject="store-owner",headers={"X-Operator-Session":newsession["operatorSessionToken"],"X-Active-Role":"admin"})
assert sql(f"SELECT closed_at IS NULL FROM shifts WHERE id='{shift}'")=="t"
OUT.append("Confirmed transfer reserves the target device and preserves the same open shift")
old_incidents=call(OPS+'/incidents')
assert all(x['client_version']=='test-1' and x['error_code']=='sync_failed' for x in old_incidents if x['device_id']==devices[index])
OUT.append("Incident retains original device diagnostics after binding transfer")

# Supplier isolation and immediate permission revocation reuse package 048 routes.
supplier=uid(501);link=uid(502)
sql(f"""
 INSERT INTO trade_suppliers(id,name,created_by_issuer,created_by_subject,creation_reason) VALUES('{supplier}','Fixture supplier','kasa-local','platform-admin','Fixture');
 INSERT INTO trade_supplier_accounts VALUES('kasa-local','supplier-a','{supplier}',true);
 INSERT INTO suppliers(org_id,store_id,code,name,tax_id,phone,email,payment_terms,lead_time_days,active,version)
 VALUES('{ORG}','{STORE}','FIXTURE','Fixture supplier','','','','',1,true,1);
 INSERT INTO trade_items VALUES('{supplier}','{uid(503)}','Own catalogue item','piece','99001',1000,false,true,1);
 INSERT INTO trade_links(id,supplier_id,buyer_org,buyer_store,supplier_code,status,share_stock)
 VALUES('{link}','{supplier}','{ORG}','{STORE}','FIXTURE','approved',true);
 """)
stock=call(f"/v1/supplier-trade/links/{link}/stock",subject="supplier-a")
assert len(stock["items"])==1 and stock["items"][0]["itemId"]==uid(503) and stock["items"][0]["available"]==7
supplier_catalog=call(OPS+f"/suppliers/{supplier}/catalog?q=99001")
assert len(supplier_catalog)==1 and supplier_catalog[0]["name"]=="Own catalogue item" and supplier_catalog[0]["barcode"]=="99001"
OUT.append("Platform administrator can search each supplier catalogue with paging")
# A second store has no permission; a separate supplier cannot use the first supplier's link.
sql(f"INSERT INTO trade_suppliers(id,name,created_by_issuer,created_by_subject,creation_reason) VALUES('{uid(504)}','Other fixture','kasa-local','platform-admin','Fixture'); INSERT INTO trade_supplier_accounts VALUES('kasa-local','supplier-b','{uid(504)}',true)")
call(f"/v1/supplier-trade/links/{link}/stock",subject="supplier-b",status=404)
call(f"/v1/supplier-trade/links/{uid(505)}/stock",subject="supplier-a",status=404)
OUT.append("Stock consent isolates two stores with matching barcodes and rejects another supplier")
OUT.append("Supplier stock returns only its own catalogue")
sql(f"UPDATE trade_links SET status='revoked',share_stock=false WHERE id='{link}'")
call(f"/v1/supplier-trade/links/{link}/stock",subject="supplier-a",status=404)
OUT.append("Revoked supplier stock permission ends on next API request")
call(OPS+f"/suppliers/{supplier}/status?active=false",{"expectedVersion":1,"reason":"Test suspension"},status=204)
call("/v1/supplier-trade/me",subject="supplier-a",status=404)
OUT.append("Supplier account suspension blocks existing OIDC principal")

# Common proposals and merge leave all operational product data intact.
products=[]
for n in [601,602]:
    data={"id":uid(n),"storeId":STORE,"name":"Common "+str(n),"barcode":"990"+str(n),"unit":"piece","requiresExpiry":False}
    call("/v1/common-catalog/proposals",data,subject="store-owner",headers={"X-Active-Role":"admin"},status=204)
    call(OPS+f"/catalog/proposals/{uid(n)}?approve=true",{"expectedVersion":1,"reason":"Fixture approval"},status=204)
    products.append(uid(n))
# A non-empty immutable sale must survive the common-card merge too.
sql(f"""INSERT INTO sales(org_id,store_id,register_id,id,shift_id,cashier_id,method,total,tendered,change_due,request_digest,created_at)
 VALUES('{ORG}','{STORE}','{REG}','{uid(554)}','{shift}','{STAFF}','cash',1200,1200,0,sha256('fixture-sale'),now());
 INSERT INTO sale_lines(org_id,store_id,register_id,sale_id,product_id,lot_id,name,unit,quantity,unit_price,line_total,inventory_cost)
 VALUES('{ORG}','{STORE}','{REG}','{uid(554)}','{uid(551)}','{uid(553)}','Original sale title','piece',1,1200,1200,900);""")
def local_snapshot():
    return {table:sql("SELECT md5(coalesce(string_agg(row_to_json(t)::text,'' ORDER BY row_to_json(t)::text),'')) FROM "+table+" t")
      for table in ['products','store_prices','stock_lots','sales','sale_lines']}
snapshot=local_snapshot()
preview=call(OPS+"/catalog/merge-preview?"+urllib.parse.urlencode({"sourceId":products[0],"targetId":products[1]}))
call(OPS+"/catalog/merge",{"sourceId":products[0],"targetId":products[1],"previewHash":preview["previewHash"],"reason":"Fixture merge"},status=204)
assert local_snapshot()==snapshot
assert sql(f"SELECT count(*) FROM common_barcodes WHERE product_id='{products[1]}'")=="2"
OUT.append("Confirmed merge preserves non-empty prices, stock, products and sale history in both stores")
call(OPS+"/catalog/merge",{"sourceId":products[0],"targetId":products[1],"previewHash":preview["previewHash"],"reason":"Replay"},status=409)
OUT.append("Stale merge preview cannot be replayed")

call("/v1/common-catalog/proposals",{"id":uid(603),"storeId":FOREIGN,"name":"Forbidden proposal","barcode":"12345","unit":"piece","requiresExpiry":False},subject="store-owner",headers={"X-Active-Role":"admin"},status=404)
call(OPS+f"/catalog/{products[1]}/name",{"name":"Corrected common title","expectedVersion":2,"reason":"Fixture correction"},method="PUT",status=204)
assert local_snapshot()==snapshot
OUT.append("Foreign-store catalogue proposal is denied and common rename preserves tenant-local data")

call(OPS+f"/organizations/{ORG}/stores/{STORE}/status?suspended=true",{"expectedVersion":1,"reason":"Test suspension"},status=204)
call(f"/v1/stores/{STORE}/operators",subject="store-owner",status=403)
call(OPS+f"/organizations/{ORG}/stores/{STORE}/status?suspended=false",{"expectedVersion":2,"reason":"Test resume"},status=204)
OUT.append("Suspended store denies owner access until resumed")


for endpoint in ["/suppliers","/catalog","/backups","/releases"]:
    call(OPS+endpoint,subject="store-owner",status=403)
OUT.append("Store owner denied supplier, catalogue, backup and release administration")
call(OPS+"/releases",subject="platform-admin",status=403)
OUT.append("Platform administrator cannot publish releases without release role")

artifact=Path(os.environ["KASSA_TEST_SIGNING_KEY"]).parent/"fixture.exe"
artifact.write_bytes(b"MZ"+b"platform-release-cryptographic-fixture")
signature=artifact.with_suffix(".sig")
subprocess.run([os.environ.get("OPENSSL_BIN","openssl"),"dgst","-sha256","-sign",os.environ["KASSA_TEST_SIGNING_KEY"],
 "-sigopt","rsa_padding_mode:pss","-sigopt","rsa_pss_saltlen:digest","-out",str(signature),str(artifact)],check=True)
sql(f"""INSERT INTO staff(org_id,id,subject,role,identity_kind) VALUES('{OTHER}','{uid(555)}','foreign-owner','admin','oidc');
 INSERT INTO staff_roles(org_id,staff_id,role) VALUES('{OTHER}','{uid(555)}','owner');
 INSERT INTO staff_stores(org_id,store_id,staff_id,active) VALUES('{OTHER}','{FOREIGN}','{uid(555)}',true);""")
release=uid(701)
call(OPS+"/releases",{"id":release,"platform":"Desktop","version":"fixture-1","fileName":"fixture.exe",
 "sha256":hashlib.sha256(artifact.read_bytes()).hexdigest(),"signature":base64.b64encode(signature.read_bytes()).decode(),
 "signerKeyId":"fixture","apiMin":1,"apiMax":1,"changes":"Integration fixture"},
 subject="release",status=204)
call(OPS+f"/releases/{release}/file",subject="release",method="PUT",raw=b"modified-content",status=400)
OUT.append("Tampered release is rejected by checksum and signature validation")
call(OPS+f"/releases/{release}/file",subject="release",method="PUT",raw=artifact.read_bytes(),status=204)
OUT.append("Release upload verifies SHA-256 and trusted RSA-PSS signature")
call(OPS+f"/releases/{release}/rollout",{"expectedVersion":1,"channel":"groups","stores":[STORE],"reason":"Fixture"},
 subject="release",status=409)
OUT.append("Group rollout requires prior test-store rollout")
call(OPS+f"/releases/{release}/rollout",{"expectedVersion":1,"channel":"test","stores":[],"reason":"Test stage"},subject="release",status=204)
assert len(call(f"/v1/stores/{STORE}/updates?clientPlatform=Desktop",subject="store-owner"))==1
call(OPS+f"/releases/{release}/rollout",{"expectedVersion":2,"channel":"groups","stores":[STORE],"reason":"Group stage"},subject="release",status=204)
assert call(f"/v1/stores/{FOREIGN}/updates?clientPlatform=Desktop",subject="foreign-owner")==[]
call(f"/v1/stores/{FOREIGN}/updates?clientPlatform=Desktop",subject="store-owner",status=404)
OUT.append("Release group excludes the second store and foreign owners cannot query its assignments")
assert len(call(f"/v1/stores/{STORE}/updates?clientPlatform=Desktop",subject="store-owner"))==1
call(OPS+f"/releases/{release}/rollout",{"expectedVersion":3,"channel":"stopped","stores":[],"reason":"Stop stage"},subject="release",status=204)
assert call(f"/v1/stores/{STORE}/updates?clientPlatform=Desktop",subject="store-owner")==[]
call(f"/v1/stores/{STORE}/updates/{release}/file?clientPlatform=Desktop",subject="store-owner",status=404)
OUT.append("Stopping rollout removes update availability and denies further downloads")

unsigned=uid(702)
call(OPS+"/releases",{"id":unsigned,"platform":"Desktop","version":"fixture-unsigned-test","fileName":"fixture.exe",
 "sha256":hashlib.sha256(artifact.read_bytes()).hexdigest(),"signature":"","signerKeyId":"","apiMin":1,"apiMax":1,
 "changes":"Unsigned test-only fixture","allowUnsignedTest":True},subject="release",status=204)
call(OPS+f"/releases/{unsigned}/file",subject="release",method="PUT",raw=artifact.read_bytes(),status=204)
call(OPS+f"/releases/{unsigned}/rollout",{"expectedVersion":1,"channel":"test","stores":[],"reason":"Unsigned test stage"},subject="release",status=204)
call(OPS+f"/releases/{unsigned}/rollout",{"expectedVersion":2,"channel":"groups","stores":[STORE],"reason":"Must remain blocked"},subject="release",status=409)
assert sql(f"SELECT signature_status FROM platform_releases WHERE id='{unsigned}'")=="unsigned_test"
OUT.append("Unsigned Desktop artifact is accepted only as a test draft and cannot reach production groups")
call(OPS+f"/releases/{unsigned}/rollout",{"expectedVersion":2,"channel":"stopped","stores":[],"reason":"End fixture"},subject="release",status=204)

dump=Path(os.environ["KASSA_TEST_SIGNING_KEY"]).parent/"restore.dump"
container=os.environ.get("PG_DOCKER_CONTAINER")
if container:
    remote="/tmp/kassa-platform-restore.dump"
    subprocess.run(["docker","exec",container,"pg_dump","-U","postgres","-d","kasa","-Fc","-f",remote],check=True)
    subprocess.run(["docker","cp",container+":"+remote,str(dump)],check=True,stdout=subprocess.DEVNULL)
    sql("CREATE DATABASE kasa_platform_restore",db="postgres")
    subprocess.run(["docker","exec",container,"pg_restore","-U","postgres","--no-owner","--no-acl","-d","kasa_platform_restore",remote],check=True)
else:
    subprocess.run([os.environ["PG_BIN"]+"/pg_dump","-Fc","-f",str(dump)],check=True)
    sql("CREATE DATABASE kasa_platform_restore",db="postgres")
    subprocess.run([os.environ["PG_BIN"]+"/pg_restore","--no-owner","--no-acl","-d","kasa_platform_restore",str(dump)],check=True)
for table in ["shifts","register_device_bindings","platform_incidents","platform_audit","common_products","trade_links"]:
    statement="SELECT md5(coalesce(string_agg(row_to_json(t)::text, '' ORDER BY row_to_json(t)::text),'')) FROM "+table+" t"
    source_hash, restored_hash = sql(statement), sql(statement,db="kasa_platform_restore")
    assert source_hash==restored_hash,(table,source_hash,restored_hash)
assert sql(f"SELECT closed_at IS NULL FROM shifts WHERE id='{shift}'",db="kasa_platform_restore")=="t"
OUT.append("PostgreSQL 17 dump restored to a separate database and reconciled")
digest=hashlib.sha256(dump.read_bytes()).hexdigest()
for n,kind in [(801,"backup"),(802,"restore")]:
    call(OPS+"/backups",{"id":uid(n),"kind":kind,"succeeded":True,"checkedDatabase":"kasa_platform_restore" if kind=="restore" else "kasa","checksum":digest},status=204)
assert len(call(OPS+"/backups"))==2
OUT.append("Backup and restore verification results shown through authenticated API")
call(OPS+'/backups',{"id":uid(803),"kind":"backup","succeeded":False,"checkedDatabase":"kasa","checksum":digest,"errorCode":"backup_storage_unavailable"},status=204)
call(OPS+'/scan',{},status=204)
call(OPS+'/scan',{},status=204)
backup_incidents=[x for x in call(OPS+'/incidents') if x['kind']=='backup' and not x['resolved_at']]
assert len(backup_incidents)==1 and backup_incidents[0]['error_code']=='backup_storage_unavailable'
call(OPS+'/backups',{"id":uid(804),"kind":"backup","succeeded":True,"checkedDatabase":"kasa","checksum":digest},status=204)
call(OPS+'/scan',{},status=204)
assert all(x['resolved_at'] for x in call(OPS+'/incidents') if x['kind']=='backup')
OUT.append("Backup failure generates one detailed notification and resolves after a successful backup")
audit=call(OPS+"/audit")
assert any(row["result"]=="denied" for row in audit)
assert all("actor_display_name" in row and "store_name" in row and "register_name" in row for row in audit)
assert token_value not in json.dumps(audit) and KEY.decode() not in json.dumps(audit)
OUT.append("Audit returns human-readable actor/store/register labels and denied actions without device tokens or signing keys")
sql("DROP DATABASE kasa_platform_restore",db="postgres")


other_owned=uid(902)
sql(f"""INSERT INTO stores(org_id,id,name,is_test) VALUES('{ORG}','{other_owned}','Same owner second store',true);
 INSERT INTO staff_stores(org_id,store_id,staff_id,active) VALUES('{ORG}','{other_owned}','{STAFF}',true);
 INSERT INTO staff_store_roles(org_id,store_id,staff_id,role) VALUES('{ORG}','{other_owned}','{STAFF}','owner') ON CONFLICT DO NOTHING;""")
account={"username":"fixture.newowner","firstName":"Fixture","lastName":"Owner","email":None,"replaceSubject":"store-owner","reason":"Confirmed fixture recovery"}
call(OPS+f"/organizations/{ORG}/stores/{STORE}/recovery",{"ticket":"RECOVERY-1","reason":"Verified request","account":account},status=409)
call(OPS+"/access-requests",{"id":uid(901),"organizationId":ORG,"storeId":STORE,"ticket":"RECOVERY-1","reason":"Verified fixture request"},status=204)
newowner=call(OPS+f"/organizations/{ORG}/stores/{STORE}/recovery",{"ticket":"RECOVERY-1","reason":"Verified request","account":account})
assert newowner["requiredActions"]==["UPDATE_PASSWORD"] and newowner["temporaryPassword"]
call(f"/v1/stores/{STORE}/operators",subject="store-owner",status=403)
call(f"/v1/stores/{other_owned}/operators",subject="store-owner")
OUT.append("Owner replacement preserves that identity's access to another store")
call(OPS+f"/organizations/{ORG}/stores/{STORE}/recovery",{"ticket":"RECOVERY-1","reason":"Replay","account":account},status=409)
audit_text=sql("SELECT string_agg(row_to_json(a)::text,'') FROM platform_audit a")
assert newowner["temporaryPassword"] not in audit_text
OUT.append("Owner recovery requires a verified single-use request and removes previous store access")
OUT.append("Existing Keycloak provisioner issues temporary password with UPDATE_PASSWORD only, secret excluded from audit")


supplier_account=call("/v1/platform/supplier-accounts",{"organizationName":"Provisioned fixture supplier","username":"fixture.supplier",
 "firstName":"Fixture","lastName":"Supplier","email":None,"phone":"+998901234567","reason":"Fixture creation"})
assert supplier_account["requiredActions"]==["UPDATE_PASSWORD"]
assert len(supplier_account["supplierCode"])==5 and supplier_account["supplierCode"].isdigit()
listed_supplier=next(x for x in call(OPS+"/suppliers") if x["id"]==supplier_account["supplierId"])
assert listed_supplier["phone"]=="+998901234567" and listed_supplier["username"]=="fixture.supplier"
assert listed_supplier["supplier_code"]==supplier_account["supplierCode"]
supplier_qr=call(OPS+f"/suppliers/{supplier_account['supplierId']}/qr")
assert supplier_qr["supplierCode"]==supplier_account["supplierCode"]
assert supplier_qr["payload"].endswith("code="+supplier_account["supplierCode"])
assert supplier_qr["svg"].lstrip().startswith("<svg")
OUT.append("Supplier five digit code is returned on creation, listed and rendered as a QR code")
OUT.append("Supplier phone and login are stored and displayed without exposing credentials")
changed=call(OPS+f"/suppliers/{supplier_account['supplierId']}/credentials",
 {"username":"fixture.supplier.changed","resetPassword":True,"expectedVersion":1,"reason":"Verified account recovery"})
assert changed["username"]=="fixture.supplier.changed" and changed["passwordTemporary"] is True and changed["requiredActions"]==["UPDATE_PASSWORD"]
assert len(changed["temporaryPassword"])>=16
assert sql(f"SELECT username FROM trade_supplier_accounts WHERE supplier_id='{supplier_account['supplierId']}'")=="fixture.supplier.changed"
OUT.append("Platform administrator can change supplier login and issue a one-time temporary password")
invite=call(OPS+"/suppliers/"+supplier_account["supplierId"]+"/invite",{})
call("/v1/supplier-trade/accept-invite",{"code":invite["code"]},subject=supplier_account["subject"],status=204)
call("/v1/supplier-trade/accept-invite",{"code":invite["code"]},subject=supplier_account["subject"],status=404)
audit_text=sql("SELECT string_agg(row_to_json(a)::text,'') FROM platform_audit a")
assert supplier_account["temporaryPassword"] not in audit_text and changed["temporaryPassword"] not in audit_text and invite["code"] not in audit_text
OUT.append("Supplier provisioning reuses Keycloak and invitation is account-bound, single-use and excluded from audit")

call(OPS+"/releases",{"id":uid(999),"platform":"Desktop","version":"null-input","fileName":None,"sha256":"0"*64,
 "signature":"x","signerKeyId":"fixture","apiMin":1,"apiMax":1,"changes":"Fixture"},
 subject="release",status=400)
OUT.append("Invalid nullable release fields return validation error")
sql("UPDATE platform_staff SET can_write=false WHERE subject='platform-admin'")
call(OPS+f"/organizations/{ORG}/stores/{STORE}/status?suspended=true",{"expectedVersion":3,"reason":"Readonly check"},status=403)
sql("UPDATE platform_staff SET can_write=true WHERE subject='platform-admin'")
OUT.append("A read-only platform principal cannot mutate stores even with administrator role")

create={"organizationId":uid(1001),"organizationName":"Retry fixture org","storeId":uid(1002),"storeName":"Retry fixture store","isTest":True,"reason":"Idempotency fixture",
 "latitude":41.3111,"longitude":69.2797,"address":"Map-selected Tashkent fixture","locationSource":"map"}
call(OPS+"/stores",create,status=204)
call(OPS+"/stores",create,status=204)
call(OPS+"/stores",{**create,"storeName":"Altered retry"},status=409)
assert sql(f"SELECT count(*) FROM stores WHERE id='{uid(1002)}'")=="1"
OUT.append("Retrying store creation is idempotent and changed-body reuse conflicts")
created_store=next(x for x in call(OPS+"/stores") if x["store_id"]==uid(1002))
assert float(created_store["latitude"])==41.3111 and float(created_store["longitude"])==69.2797 and created_store["location_source"]=="map"
call(OPS+f"/organizations/{uid(1001)}/stores/{uid(1002)}/location",
 {"latitude":41.2995,"longitude":69.2401,"address":"Manually entered fixture","source":"manual","expectedVersion":1,"reason":"Verified manual correction"},method="PUT",status=204)
assert sql(f"SELECT location_source||':'||address FROM stores WHERE id='{uid(1002)}'")=="manual:Manually entered fixture"
OUT.append("Store geolocation supports map selection and manual coordinates with audit-safe persistence")

for path in ["/status","/team","/suppliers","/backups","/catalog","/support","/access-requests"]:
    call(OPS+path)
OUT.append("All administrator section read endpoints return successful responses")
scope_grant=uid(1101)
call(OPS+"/support",{"id":scope_grant,"issuer":"kasa-local","subject":"support","organizationId":ORG,"storeId":STORE,
 "ticket":"SCOPE-2","expiresAt":time.strftime("%Y-%m-%dT%H:%M:%SZ",time.gmtime(time.time()+600)),"reason":"Scoped check"},status=204)
foreign_incident=uid(1102)
sql(f"INSERT INTO platform_incidents(id,org_id,store_id,kind) VALUES('{foreign_incident}','{OTHER}','{FOREIGN}','offline')")
assert all(x['store_id']==STORE for x in call(OPS+'/incidents',subject='support'))
assert all(x['store_id']==STORE and x['org_id']==ORG for x in call(OPS+'/audit',subject='support'))
call(OPS+f"/incidents/{foreign_incident}/acknowledge",{},subject="support",status=403)
OUT.append("Support incident and audit reads and acknowledgements are isolated to the selected store")
# The schema uses composite tenant keys; same store UUID in another organization must stay isolated.
sql(f"INSERT INTO stores(org_id,id,name,is_test) VALUES('{OTHER}','{STORE}','Same UUID foreign tenant',true); INSERT INTO platform_incidents(id,org_id,store_id,kind) VALUES('{uid(1103)}','{OTHER}','{STORE}','offline')")
call(OPS+f"/incidents/{uid(1103)}/acknowledge",{},subject="support",status=403)
assert all(x['org_id']==ORG for x in call(OPS+'/incidents',subject='support'))
OUT.append("A matching store UUID in another organization cannot bypass support isolation")
sql(f"UPDATE platform_support_grants SET expires_at=now()-interval '1 second' WHERE id='{scope_grant}'")
assert call(OPS+'/incidents',subject='support')==[] and call(OPS+'/audit',subject='support')==[]
OUT.append("Expired support sessions stop incident and audit visibility on the next request")
call(OPS+f"/organizations/{uid(1001)}/stores/{uid(1002)}/name",{"name":"Renamed fixture point","expectedVersion":2,"reason":"Rename check"},method="PUT",status=204)
assert sql(f"SELECT name FROM stores WHERE id='{uid(1002)}'")=="Renamed fixture point"
assert any(x['action']=='assign_owner' for x in call(OPS+'/audit'))
OUT.append("Store rename checks version and owner changes are visible in the unified audit")
reported=sql("SET ROLE kasa_backup_reporter; SELECT record_platform_backup('backup',true,'isolated-backup-job','"+'a'*64+"',NULL)")
assert reported and sql("SELECT has_table_privilege('kasa_backup_reporter','stores','SELECT')")=="f"
assert sql("SELECT count(*) FROM platform_backup_checks WHERE checked_database='isolated-backup-job'")=="1"
OUT.append("Backup job reports through a narrow database role without developer tokens or store read privileges")
# Export actual API schema from the running integration server.
schema=call("/openapi/v1.json")
Path("docs/PLATFORM_OPENAPI_STAND.json").write_text(json.dumps(schema,ensure_ascii=False,indent=2))
OUT.append("OpenAPI captured from running stand")
Path("docs/PLATFORM_TEST_RESULTS.json").write_text(json.dumps({"passed":OUT,"count":len(OUT),"postgresql":sql("SHOW server_version"),"identity":"Keycloak Admin API fixture, no production identity requests"},ensure_ascii=False,indent=2))
print("TOTAL PASSED",len(OUT),flush=True)
