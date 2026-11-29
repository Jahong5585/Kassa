import assert from "node:assert/strict";
import {createAuth} from "../deploy/platform-admin/auth.mjs";

const issuer="https://kassa.example/auth/realms/kasa";
const values=new Map();
globalThis.sessionStorage={setItem:(key,value)=>values.set(key,value),getItem:key=>values.get(key)??null,removeItem:key=>values.delete(key)};
globalThis.location={origin:"https://kassa.example",pathname:"/platform-admin/",search:"?code=fixture-code&state=fixture-state&iss="+encodeURIComponent(issuer)};
globalThis.history={replaceState(){}};
let refreshes=0;
globalThis.fetch=async (url,options={})=>{
  if(String(url).endsWith("/.well-known/openid-configuration"))return {ok:true,json:async()=>({
    issuer,authorization_endpoint:issuer+"/protocol/openid-connect/auth",token_endpoint:issuer+"/protocol/openid-connect/token",
    code_challenge_methods_supported:["S256"]})};
  const body=new URLSearchParams(options.body);
  if(body.get("grant_type")==="authorization_code")return {ok:true,json:async()=>({access_token:"access-one",refresh_token:"refresh-one",token_type:"Bearer",expires_in:300})};
  if(body.get("grant_type")==="refresh_token"){
    refreshes++;
    assert.equal(body.get("refresh_token"),"refresh-one");
    return {ok:true,json:async()=>({access_token:"access-two",refresh_token:"refresh-two",token_type:"Bearer",expires_in:300})};
  }
  throw new Error("unexpected request");
};
sessionStorage.setItem("kasa-platform-pkce",JSON.stringify({verifier:"fixture-verifier",state:"fixture-state",created:Date.now()}));
const auth=createAuth({issuer,clientId:"platform-admin",redirectUri:"https://kassa.example/platform-admin/"});
await auth.callback();
assert.equal(await auth.token(),"access-one");
assert.equal(await auth.token(true),"access-two");
assert.equal(refreshes,1);
auth.clear();
assert.equal(await auth.token(),"");
console.log("PASS active platform session refreshes without another login");
