"""Supplier catalog, orders, settlement and stock permissions against a disposable local API."""
import base64
import concurrent.futures
import hashlib
import hmac
import json
import os
import subprocess
import time
import urllib.error
import urllib.request
import uuid

BASE = os.environ["POS_TEST_URL"]
assert BASE.startswith("http://127.0.0.1:")
STORE = "00000000-0000-0000-0000-000000000011"
OTHER_STORE = "00000000-0000-0000-0000-000000000012"
SUPPLIER = "/v1/supplier-trade"
BUYER = f"/v1/stores/{STORE}/supplier-trade"

def token(subject):
    encode = lambda value: base64.urlsafe_b64encode(value).rstrip(b"=")
    payload = {"iss": "kasa-local", "aud": os.environ["Auth__Audience"], "sub": subject,
               "iat": int(time.time()), "exp": int(time.time()) + 300}
    if subject == "developer-fixture":
        payload.update(acr=os.environ["Auth__AdminAcr"], amr=["webauthn"], usb_key_verified="true")
    data = encode(b'{"alg":"HS256","typ":"JWT"}') + b"." + encode(json.dumps(payload).encode())
    return (data + b"." + encode(hmac.digest(os.environ["Auth__DevelopmentKey"].encode(), data, hashlib.sha256))).decode()

def call(path, body=None, expected=200, *, subject="admin-owner", role="admin", method=None, session=None):
    headers = {"Content-Type": "application/json", "X-Active-Role": role}
    if session:
        headers["X-Operator-Session"] = session
    if subject:
        headers["Authorization"] = "Bearer " + token(subject)
    request = urllib.request.Request(BASE + path, data=None if body is None else json.dumps(body).encode(),
                                     headers=headers, method=method)
    try:
        with urllib.request.urlopen(request, timeout=20) as response:
            status, data = response.status, response.read()
    except urllib.error.HTTPError as error:
        status, data = error.code, error.read()
    result = json.loads(data) if data else None
    assert status == expected, (path, status, expected, result)
    return result

def sql(query):
    return subprocess.run(
        ["docker", "exec", "-i", os.environ["POS_TEST_DB_CONTAINER"],
         "psql", "-XAt", "-U", "kasa_owner", "-d", "kasa", "-v", "ON_ERROR_STOP=1"],
        input=query, text=True, check=True, capture_output=True).stdout.strip()

def vendor(path, *args, **kwargs):
    return call(SUPPLIER + path, *args, subject="vendor-a", **kwargs)

supplier_id, outsider_id = uuid.uuid4(), uuid.uuid4()
sql(f"""
INSERT INTO trade_suppliers(id,name,created_by_issuer,created_by_subject,creation_reason)
VALUES ('{supplier_id}','Demo Trade','kasa-local','developer','Integration fixture'),
       ('{outsider_id}','Other Trade','kasa-local','developer','Integration fixture');
INSERT INTO trade_supplier_accounts(issuer,subject,supplier_id)
VALUES ('kasa-local','vendor-a','{supplier_id}'),('kasa-local','vendor-b','{outsider_id}');
""")
call(SUPPLIER + "/me", expected=401, subject=None)
call(SUPPLIER + "/me", expected=404)
vendor("/me")
call("/v1/platform/supplier-accounts", {"organizationName": "Unauthorised", "username": "fake-vendor", "reason": "Permission check", "email": "fake@example.org"}, 403)
if os.environ.get("POS_TEST_TRADE_PROVISIONING") == "1":
    sql("""INSERT INTO platform_staff(issuer,subject,can_read,can_write,active)
           VALUES ('kasa-local','developer-fixture',true,true,true)""")
    account = call("/v1/platform/supplier-accounts",
                   {"organizationName": "Created on fixture", "username": "test-supply", "reason": "Verify provisioning"},
                   subject="developer-fixture")
    assert account["role"] == "supplier" and account["passwordTemporary"]
    assert len(account["temporaryPassword"]) >= 16
    assert account["requiredActions"] == ["UPDATE_PASSWORD"]
    assert call(SUPPLIER + "/me", subject=account["subject"])["id"] == account["supplierId"]
    assert sql("SELECT creation_reason FROM trade_suppliers WHERE name='Created on fixture'") == "Verify provisioning"

operator = next(row for row in call(f"/v1/stores/{STORE}/operators")["items"] if row["isOwner"])
session = call(f"/v1/stores/{STORE}/operator-sessions",
               {"operatorId": operator["operatorId"], "password": None, "deviceId": str(uuid.uuid4())})
assert session["idleExpiresAt"] == session["absoluteExpiresAt"]
session_id = session["sessionId"]
sql(f"UPDATE operator_sessions SET idle_expires_at=now()+interval '1 minute' WHERE id='{session_id}'")
current = call("/v1/operator-sessions/current", session=session["operatorSessionToken"])
assert current["idleExpiresAt"] == current["absoluteExpiresAt"]
sql(f"UPDATE operator_sessions SET idle_expires_at=now()-interval '1 minute',absolute_expires_at=now()-interval '1 minute' WHERE id='{session_id}'")
call("/v1/operator-sessions/current", expected=401, session=session["operatorSessionToken"])
item_id, other_id = str(uuid.uuid4()), str(uuid.uuid4())
item = {"id": item_id, "name": "Test item", "unit": "piece", "barcode": "9600754812346",
        "unitPrice": 3500, "requiresExpiry": False, "active": True, "version": 0}
created = vendor("/catalog", item, method="PUT")
assert vendor("/catalog", item, method="PUT") == created
call(SUPPLIER + "/catalog", {**item, "id": other_id, "name": "Other supplier item"}, method="PUT", subject="vendor-b")
assert [r["id"] for r in vendor("/catalog")] == [item_id]
code = call(BUYER + "/invite", {})["code"]
link = vendor("/links", {"inviteCode": code})
link_id = link["id"]
assert vendor("/links", {"inviteCode": code}) == link
catalog = BUYER + f"/links/{link_id}/catalog"
stock = f"/links/{link_id}/stock"
call(catalog, expected=409)
decision = BUYER + f"/links/{link_id}"
link = call(decision, {"expectedVersion": link["version"], "decision": "approve"})
assert [r["id"] for r in call(catalog)] == [item_id]
call(f"/v1/stores/{OTHER_STORE}/supplier-trade/links/{link_id}/catalog", expected=404, subject="admin-foreign")
vendor(stock, expected=404)
link = call(decision, {"expectedVersion": link["version"], "decision": "share"})
assert vendor(stock)["items"][0]["available"] == 0
call(SUPPLIER + stock, expected=404, subject="vendor-b")

def transaction(payment, count, correction=False):
    identity = str(uuid.uuid4())
    request = {"id": identity, "linkId": link_id, "items": [{"itemId": item_id, "quantity": count + 1}]}
    order = call(BUYER + "/orders", request)
    assert call(BUYER + "/orders", request) == order
    assert any(row["id"] == identity for row in vendor("/orders"))
    dispatch = {"expectedVersion": order["version"], "payment": payment,
                "items": [{"itemId": item_id, "quantity": count}]}
    path = f"/orders/{identity}"
    sent = vendor(path + "/dispatch", dispatch)
    assert vendor(path + "/dispatch", dispatch) == sent
    assert int(sql(f"SELECT count(*) FROM receiving_documents WHERE id='{identity}'")) == 0
    if correction:
        corrected = call(BUYER + path + "/review", {"expectedVersion": sent["version"], "reason": "Specify payment"})
        assert corrected["status"] == "correction"
        sent = vendor(path + "/dispatch", {**dispatch, "expectedVersion": corrected["version"]})
    accept = {"expectedVersion": sent["version"], "payment": payment, "confirmPayment": True}
    call(BUYER + path + "/accept", {**accept, "confirmPayment": False}, expected=400)
    with concurrent.futures.ThreadPoolExecutor(2) as executor:
        results = list(executor.map(lambda _: call(BUYER + path + "/accept", accept), range(2)))
    assert results[0] == results[1] and results[0]["receiptId"] == identity, results
    assert sql(f"SELECT status FROM receiving_documents WHERE id='{identity}'") == "posted"
    assert sql(f"SELECT sum(quantity) FROM receiving_movements WHERE receipt_id='{identity}'") == f"{count}.000"
    paid_rows = sql(f"SELECT count(*) FROM supplier_payments WHERE id='{identity}'")
    assert paid_rows == ("1" if payment == "paid" else "0"), paid_rows

transaction("debt", 3)
transaction("paid", 2, correction=True)
items = vendor(stock)["items"]
assert len(items) == 1 and items[0]["itemId"] == item_id and items[0]["available"] == 5, items
link = call(decision, {"expectedVersion": link["version"], "decision": "hide"})
vendor(stock, expected=404)
call(decision, {"expectedVersion": link["version"], "decision": "revoke"})
call(catalog, expected=409)
print("PASS supplier trade: isolated identities and stores, catalogue, invite, quantities, corrections, debt and payment, exact concurrent acceptance, stock grants and revocation")
