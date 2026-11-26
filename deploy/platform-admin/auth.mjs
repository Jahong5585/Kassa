// Only the API authorizes platform operations. The client uses the access
// token and does not consume any identity or role claims from the ID token.
const transactionKey = "kasa-platform-pkce";
const encode = bytes => btoa(String.fromCharCode(...bytes))
  .replaceAll("+", "-").replaceAll("/", "_").replace(/=+$/, "");
const random = () => encode(crypto.getRandomValues(new Uint8Array(32)));

export function createAuth(config) {
  let accessToken = "";
  let expires = 0;

  async function metadata() {
    const issuer = new URL(config.issuer);
    const validEndpoint = value => {
      const endpoint = new URL(value);
      if (endpoint.origin !== issuer.origin || endpoint.protocol !== "https:" ||
          !endpoint.pathname.startsWith(issuer.pathname + "/protocol/openid-connect/")) {
        throw new Error("Unexpected authorization endpoint");
      }
      return endpoint.href;
    };
    const result = await fetch(issuer.href + "/.well-known/openid-configuration", {
      credentials: "omit", redirect: "error", cache: "no-store"
    });
    if (!result.ok) throw new Error("OIDC discovery failed");
    const doc = await result.json();
    if (doc.issuer !== issuer.href || !doc.code_challenge_methods_supported?.includes("S256")) {
      throw new Error("Unexpected issuer or PKCE configuration");
    }
    return {authorize: validEndpoint(doc.authorization_endpoint), token: validEndpoint(doc.token_endpoint)};
  }

  function redirectUri() {
    const uri = new URL(config.redirectUri);
    if (uri.protocol !== "https:" || uri.origin !== location.origin ||
        uri.pathname !== location.pathname || uri.search || uri.hash) {
      throw new Error("Register the platform page as the exact HTTPS callback");
    }
    return uri.href;
  }

  return {
    token: () => Date.now() < expires ? accessToken : "",
    clear: () => { accessToken = ""; expires = 0; sessionStorage.removeItem(transactionKey); },
    async signIn() {
      const redirect = redirectUri();
      const endpoints = await metadata();
      const verifier = random();
      const state = random();
      const challenge = encode(new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier))));
      sessionStorage.setItem(transactionKey, JSON.stringify({verifier, state, created: Date.now()}));
      const url = new URL(endpoints.authorize);
      url.search = new URLSearchParams({
        response_type: "code", client_id: config.clientId, redirect_uri: redirect,
        scope: "openid", state, code_challenge: challenge, code_challenge_method: "S256"
      }).toString();
      if (config.acrValues) url.searchParams.set("acr_values", config.acrValues);
      location.assign(url.href);
    },
    async callback() {
      const params = new URLSearchParams(location.search);
      if (!params.has("code") && !params.has("error")) return;
      history.replaceState(null, "", location.pathname);
      const saved = sessionStorage.getItem(transactionKey);
      sessionStorage.removeItem(transactionKey);
      const transaction = saved ? JSON.parse(saved) : null;
      if (params.has("error") || !transaction || params.get("state") !== transaction.state ||
          Date.now() - transaction.created > 10 * 60 * 1000 || !params.get("code") ||
          (params.has("iss") && params.get("iss") !== config.issuer)) {
        throw new Error("Invalid authorization response");
      }
      const endpoints = await metadata();
      const response = await fetch(endpoints.token, {
        method: "POST", credentials: "omit", cache: "no-store", redirect: "error",
        body: new URLSearchParams({
          grant_type: "authorization_code", client_id: config.clientId, code: params.get("code"),
          redirect_uri: redirectUri(), code_verifier: transaction.verifier
        })
      });
      if (!response.ok) throw new Error("Token exchange failed");
      const token = await response.json();
      if (typeof token.access_token !== "string" || !token.access_token ||
          token.token_type?.toLowerCase() !== "bearer" || !Number.isFinite(token.expires_in) || token.expires_in <= 0) {
        throw new Error("Invalid access token response");
      }
      accessToken = token.access_token;
      expires = Date.now() + token.expires_in * 1000;
    }
  };
}
