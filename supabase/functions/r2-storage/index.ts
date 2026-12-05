import {
  corsHeaders,
  createServiceAdminClient,
  isDeviceBlocked,
  isDeviceTokenActive,
  isValidDeviceId,
  jsonResponse,
  normalizeDeviceId,
  verifyAdminSecretAndDevice,
} from "../_shared/admin-auth.ts";

type R2Config = {
  endpoint: string;
  accessKey: string;
  secretKey: string;
  bucket: string;
};

type R2FileItem = {
  key: string;
  fileName: string;
  size: number;
  lastModified: string;
};

const enc = new TextEncoder();

function toHex(bytes: ArrayBuffer | Uint8Array): string {
  const arr = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  return Array.from(arr, (b) => b.toString(16).padStart(2, "0")).join("");
}

async function sha256Hex(data: string | Uint8Array): Promise<string> {
  const input = typeof data === "string" ? enc.encode(data) : data;
  const digest = await crypto.subtle.digest("SHA-256", input);
  return toHex(digest);
}

async function hmacSha256(key: ArrayBuffer | Uint8Array, message: string): Promise<ArrayBuffer> {
  const cryptoKey = await crypto.subtle.importKey(
    "raw",
    key instanceof Uint8Array ? key : new Uint8Array(key),
    { name: "HMAC", hash: "SHA-256" },
    false,
    ["sign"],
  );
  return await crypto.subtle.sign("HMAC", cryptoKey, enc.encode(message));
}

async function getSigningKey(
  secretKey: string,
  dateStamp: string,
  region: string,
  service: string,
): Promise<ArrayBuffer> {
  const kDate = await hmacSha256(enc.encode(`AWS4${secretKey}`), dateStamp);
  const kRegion = await hmacSha256(kDate, region);
  const kService = await hmacSha256(kRegion, service);
  return await hmacSha256(kService, "aws4_request");
}

function encodeRfc3986(value: string): string {
  return encodeURIComponent(value).replace(
    /[!'()*]/g,
    (ch) => `%${ch.charCodeAt(0).toString(16).toUpperCase()}`,
  );
}

function encodeS3KeyPath(key: string): string {
  return key
    .split("/")
    .map((segment) => encodeRfc3986(segment))
    .join("/");
}

function normalizeS3Key(rawKey: unknown): string {
  if (typeof rawKey !== "string") return "";
  const cleaned = rawKey.trim().replace(/\\/g, "/").replace(/^\/+/, "");
  if (!cleaned || cleaned.includes("..") || /[\r\n\0]/.test(cleaned)) {
    return "";
  }
  return cleaned;
}

function getR2Config(bucketType: string): R2Config | null {
  if (bucketType === "bypass") {
    const endpoint = Deno.env.get("R2_ENDPOINT")?.trim().replace(/\/+$/, "") ?? "";
    const accessKey = Deno.env.get("R2_ACCESS_KEY")?.trim() ?? "";
    const secretKey = Deno.env.get("R2_SECRET_KEY")?.trim() ?? "";
    const bucket = Deno.env.get("R2_BUCKET")?.trim() ?? "";
    if (!endpoint || !accessKey || !secretKey || !bucket) return null;
    return { endpoint, accessKey, secretKey, bucket };
  }

  if (bucketType === "onlinefix") {
    const endpoint = Deno.env.get("ONLINEFIX_R2_ENDPOINT")?.trim().replace(/\/+$/, "") ?? "";
    const accessKey = Deno.env.get("ONLINEFIX_R2_ACCESS_KEY")?.trim() ?? "";
    const secretKey = Deno.env.get("ONLINEFIX_R2_SECRET_KEY")?.trim() ?? "";
    const bucket = Deno.env.get("ONLINEFIX_R2_BUCKET")?.trim() ?? "";
    if (!endpoint || !accessKey || !secretKey || !bucket) return null;
    return { endpoint, accessKey, secretKey, bucket };
  }

  return null;
}

function isAllowedKeyForBucket(bucketType: string, key: string, isAdmin: boolean): boolean {
  const lower = key.toLowerCase();
  if (bucketType === "bypass") {
    return lower.startsWith("gamebypass/") ||
      lower === "tutorials/custom_launch_tutorials.json" ||
      (isAdmin && lower.startsWith("test_ping/"));
  }
  if (bucketType === "onlinefix") {
    return lower.startsWith("onlinefix/") ||
      lower.startsWith("pfp/") ||
      (isAdmin && lower.startsWith("test_ping/"));
  }
  return false;
}

async function createPresignedUrl(
  config: R2Config,
  method: "GET" | "PUT",
  key: string,
  expiresSeconds: number,
): Promise<string> {
  const now = new Date();
  const amzDate = now.toISOString().replace(/[:-]|\.\d{3}/g, "");
  const dateStamp = amzDate.slice(0, 8);
  const region = "auto";
  const service = "s3";
  const host = new URL(config.endpoint).host;
  const canonicalUri = `/${encodeRfc3986(config.bucket)}/${encodeS3KeyPath(key)}`;
  const credentialScope = `${dateStamp}/${region}/${service}/aws4_request`;

  const queryEntries: Array<[string, string]> = [
    ["X-Amz-Algorithm", "AWS4-HMAC-SHA256"],
    ["X-Amz-Credential", `${config.accessKey}/${credentialScope}`],
    ["X-Amz-Date", amzDate],
    ["X-Amz-Expires", String(expiresSeconds)],
    ["X-Amz-SignedHeaders", "host"],
  ];
  queryEntries.sort((a, b) => a[0].localeCompare(b[0]));

  const canonicalQueryString = queryEntries
    .map(([k, v]) => `${encodeRfc3986(k)}=${encodeRfc3986(v)}`)
    .join("&");

  const canonicalRequest = [
    method,
    canonicalUri,
    canonicalQueryString,
    `host:${host}\n`,
    "host",
    "UNSIGNED-PAYLOAD",
  ].join("\n");

  const stringToSign = [
    "AWS4-HMAC-SHA256",
    amzDate,
    credentialScope,
    await sha256Hex(canonicalRequest),
  ].join("\n");

  const signingKey = await getSigningKey(config.secretKey, dateStamp, region, service);
  const signature = toHex(await hmacSha256(signingKey, stringToSign));

  return `${config.endpoint}${canonicalUri}?${canonicalQueryString}&X-Amz-Signature=${signature}`;
}

async function signedR2Request(
  config: R2Config,
  method: "GET" | "HEAD" | "PUT" | "DELETE",
  key: string,
  queryString = "",
  body?: Uint8Array,
  contentType?: string,
): Promise<Response> {
  const now = new Date();
  const amzDate = now.toISOString().replace(/[:-]|\.\d{3}/g, "");
  const dateStamp = amzDate.slice(0, 8);
  const region = "auto";
  const service = "s3";
  const host = new URL(config.endpoint).host;

  const canonicalUri = key
    ? `/${encodeRfc3986(config.bucket)}/${encodeS3KeyPath(key)}`
    : `/${encodeRfc3986(config.bucket)}`;

  const payloadHash = body ? await sha256Hex(body) : await sha256Hex("");

  const headersList: Array<[string, string]> = [
    ["host", host],
    ["x-amz-content-sha256", payloadHash],
    ["x-amz-date", amzDate],
  ];
  if (contentType) {
    headersList.push(["content-type", contentType]);
  }
  headersList.sort((a, b) => a[0].localeCompare(b[0]));

  const canonicalHeaders = headersList.map(([k, v]) => `${k}:${v}\n`).join("");
  const signedHeaders = headersList.map(([k]) => k).join(";");

  const canonicalRequest = [
    method,
    canonicalUri,
    queryString,
    canonicalHeaders,
    signedHeaders,
    payloadHash,
  ].join("\n");

  const credentialScope = `${dateStamp}/${region}/${service}/aws4_request`;
  const stringToSign = [
    "AWS4-HMAC-SHA256",
    amzDate,
    credentialScope,
    await sha256Hex(canonicalRequest),
  ].join("\n");

  const signingKey = await getSigningKey(config.secretKey, dateStamp, region, service);
  const signature = toHex(await hmacSha256(signingKey, stringToSign));
  const authorization =
    `AWS4-HMAC-SHA256 Credential=${config.accessKey}/${credentialScope}, SignedHeaders=${signedHeaders}, Signature=${signature}`;

  const url = queryString
    ? `${config.endpoint}${canonicalUri}?${queryString}`
    : `${config.endpoint}${canonicalUri}`;

  const headers: Record<string, string> = {
    "x-amz-date": amzDate,
    "x-amz-content-sha256": payloadHash,
    Authorization: authorization,
  };
  if (contentType) {
    headers["Content-Type"] = contentType;
  }

  return await fetch(url, {
    method,
    headers,
    body,
  });
}

function decodeXmlEntities(text: string): string {
  return text
    .replaceAll("&amp;", "&")
    .replaceAll("&lt;", "<")
    .replaceAll("&gt;", ">")
    .replaceAll("&quot;", '"')
    .replaceAll("&apos;", "'");
}

function parseListObjectsXml(xml: string, folderPrefix: string): {
  files: R2FileItem[];
  isTruncated: boolean;
  nextContinuationToken: string;
} {
  const files: R2FileItem[] = [];
  const contentsRegex = /<Contents>([\s\S]*?)<\/Contents>/gi;
  let match: RegExpExecArray | null;
  while ((match = contentsRegex.exec(xml)) !== null) {
    const block = match[1];
    const keyMatch = /<Key>([\s\S]*?)<\/Key>/i.exec(block);
    if (!keyMatch) continue;
    const key = decodeXmlEntities(keyMatch[1].trim());
    if (key.endsWith("/")) continue;
    if (folderPrefix && !key.toLowerCase().startsWith(folderPrefix.toLowerCase())) {
      continue;
    }

    const sizeMatch = /<Size>(\d+)<\/Size>/i.exec(block);
    const modMatch = /<LastModified>([\s\S]*?)<\/LastModified>/i.exec(block);
    const size = sizeMatch ? Number(sizeMatch[1]) : 0;
    const lastModified = modMatch ? modMatch[1].trim() : new Date(0).toISOString();
    const parts = key.split("/");
    files.push({
      key,
      fileName: parts[parts.length - 1] ?? key,
      size: Number.isFinite(size) ? size : 0,
      lastModified,
    });
  }

  const truncatedMatch = /<IsTruncated>(true|false)<\/IsTruncated>/i.exec(xml);
  const tokenMatch = /<NextContinuationToken>([\s\S]*?)<\/NextContinuationToken>/i.exec(xml);

  return {
    files,
    isTruncated: truncatedMatch?.[1].toLowerCase() === "true",
    nextContinuationToken: tokenMatch ? decodeXmlEntities(tokenMatch[1].trim()) : "",
  };
}

async function listObjects(config: R2Config, folderPrefix: string): Promise<R2FileItem[]> {
  const allFiles: R2FileItem[] = [];
  let continuationToken = "";

  do {
    const params: Array<[string, string]> = [["list-type", "2"]];
    if (folderPrefix) params.push(["prefix", folderPrefix]);
    if (continuationToken) params.push(["continuation-token", continuationToken]);
    params.sort((a, b) => a[0].localeCompare(b[0]));

    const queryString = params
      .map(([k, v]) => `${encodeRfc3986(k)}=${encodeRfc3986(v)}`)
      .join("&");

    const response = await signedR2Request(config, "GET", "", queryString);
    const xml = await response.text();
    if (!response.ok) {
      throw new Error(`R2 list failed (HTTP ${response.status}): ${xml}`);
    }

    const parsed = parseListObjectsXml(xml, folderPrefix);
    allFiles.push(...parsed.files);
    continuationToken = parsed.isTruncated ? parsed.nextContinuationToken : "";
  } while (continuationToken);

  return allFiles;
}

Deno.serve(async (request: Request) => {
  if (request.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }
  if (request.method !== "POST") {
    return jsonResponse(405, { error: "Method not allowed." });
  }

  let body: Record<string, unknown>;
  try {
    body = await request.json();
  } catch {
    return jsonResponse(400, { error: "Invalid request body." });
  }

  const action = typeof body.action === "string" ? body.action.trim() : "";
  const bucketType = typeof body.bucketType === "string" ? body.bucketType.trim().toLowerCase() : "bypass";
  const deviceId = normalizeDeviceId(body.deviceId);

  if (!isValidDeviceId(deviceId)) {
    return jsonResponse(400, { error: "Valid deviceId is required." });
  }

  const r2Config = getR2Config(bucketType);
  if (!r2Config) {
    return jsonResponse(503, { error: `R2 storage '${bucketType}' is not configured on the server.` });
  }

  let admin;
  try {
    admin = createServiceAdminClient();
  } catch (error) {
    console.error("r2-storage client error:", error);
    return jsonResponse(503, { error: "Supabase admin configuration is missing." });
  }

  if (await isDeviceBlocked(admin, deviceId)) {
    return jsonResponse(403, { error: "Device is blocked." });
  }

  try {
    if (action === "list") {
      const folderPrefix = typeof body.folderPrefix === "string"
        ? body.folderPrefix.trim().replace(/^\/+/, "")
        : (bucketType === "onlinefix" ? "onlinefix/" : "gamebypass/");

      if (folderPrefix.startsWith("test_ping/")) {
        const auth = await verifyAdminSecretAndDevice(request, admin, deviceId);
        if (!auth.ok) return auth.response;
      } else if (
        !folderPrefix.toLowerCase().startsWith("gamebypass/") &&
        !folderPrefix.toLowerCase().startsWith("onlinefix/")
      ) {
        return jsonResponse(400, { error: "Invalid folderPrefix." });
      }

      const files = await listObjects(r2Config, folderPrefix);
      return jsonResponse(200, { files });
    }

    if (action === "sign-download") {
      const key = normalizeS3Key(body.key);
      if (!key || !isAllowedKeyForBucket(bucketType, key, false)) {
        return jsonResponse(400, { error: "Invalid or disallowed storage key." });
      }
      const url = await createPresignedUrl(r2Config, "GET", key, 300);
      return jsonResponse(200, { url, key, expiresIn: 300 });
    }

    if (action === "sign-onlinefix-request-upload") {
      const appId = typeof body.appId === "number" ? body.appId : Number(body.appId);
      if (!Number.isInteger(appId) || appId <= 0) {
        return jsonResponse(400, { error: "Valid appId is required." });
      }

      const tokenActive = await isDeviceTokenActive(admin, deviceId);
      if (!tokenActive) {
        return jsonResponse(403, { error: "Active device token is required." });
      }

      const { data: catalogRow } = await admin
        .from("hzmanifest_files")
        .select("app_id")
        .eq("app_id", appId)
        .limit(1)
        .maybeSingle();

      if (!catalogRow) {
        return jsonResponse(404, { error: "Manifest record must exist before attaching OnlineFix package." });
      }

      const onlineFixConfig = getR2Config("onlinefix");
      if (!onlineFixConfig) {
        return jsonResponse(503, { error: "OnlineFix R2 storage is not configured." });
      }

      const remoteKey = `onlinefix/${appId}.zip`;
      const headResp = await signedR2Request(onlineFixConfig, "HEAD", remoteKey);
      if (headResp.ok) {
        return jsonResponse(409, { error: "OnlineFix package already exists in storage.", key: remoteKey });
      }

      const uploadUrl = await createPresignedUrl(onlineFixConfig, "PUT", remoteKey, 300);
      return jsonResponse(200, { uploadUrl, key: remoteKey, expiresIn: 300 });
    }

    if (action === "avatar-upload" || action === "avatar-delete") {
      const userId = typeof body.userId === "number" ? body.userId : Number(body.userId);
      if (!Number.isInteger(userId) || userId <= 0) {
        return jsonResponse(400, { error: "Valid userId is required." });
      }

      const { data: ownerRow, error: ownerErr } = await admin
        .from("user_profiles")
        .select("id, device_id")
        .eq("id", userId)
        .maybeSingle();

      const isOwner = Boolean(ownerRow && ownerRow.device_id === deviceId);
      if (ownerErr || !isOwner) {
        if (action === "avatar-delete") {
          const adminCheck = await verifyAdminSecretAndDevice(request, admin, deviceId);
          if (!adminCheck.ok) {
            return jsonResponse(403, { error: "You can only modify your own profile avatar." });
          }
        } else {
          return jsonResponse(403, { error: "You can only modify your own profile avatar." });
        }
      }

      const onlineFixConfig = getR2Config("onlinefix");
      if (!onlineFixConfig) {
        return jsonResponse(503, { error: "Avatar storage is not configured." });
      }

      const key = `pfp/${userId}.jpg`;

      if (action === "avatar-delete") {
        const delResp = await signedR2Request(onlineFixConfig, "DELETE", key);
        if (!delResp.ok && delResp.status !== 404) {
          return jsonResponse(502, { error: `Failed to delete avatar (HTTP ${delResp.status}).` });
        }
        return jsonResponse(200, { success: true, key });
      }

      const dataBase64 = typeof body.dataBase64 === "string" ? body.dataBase64.trim() : "";
      if (!dataBase64) {
        return jsonResponse(400, { error: "Avatar image payload is empty." });
      }

      const raw = Uint8Array.from(atob(dataBase64), (c) => c.charCodeAt(0));
      if (raw.length === 0 || raw.length > 2 * 1024 * 1024) {
        return jsonResponse(400, { error: "Avatar image must be between 1 byte and 2 MB." });
      }

      const isJpeg = raw.length >= 3 && raw[0] === 0xff && raw[1] === 0xd8 && raw[2] === 0xff;
      const isPng = raw.length >= 4 && raw[0] === 0x89 && raw[1] === 0x50 && raw[2] === 0x4e && raw[3] === 0x47;
      if (!isJpeg && !isPng) {
        return jsonResponse(400, { error: "Only JPEG or PNG avatar images are allowed." });
      }

      const putResp = await signedR2Request(onlineFixConfig, "PUT", key, "", raw, "image/jpeg");
      if (!putResp.ok) {
        const errText = await putResp.text().catch(() => "");
        return jsonResponse(502, { error: `Failed to upload avatar (HTTP ${putResp.status}): ${errText}` });
      }

      return jsonResponse(200, { success: true, key });
    }

    // Admin-only actions
    const adminCheck = await verifyAdminSecretAndDevice(request, admin, deviceId);
    if (!adminCheck.ok) {
      return adminCheck.response;
    }

    if (action === "sign-upload") {
      const key = normalizeS3Key(body.key);
      if (!key || !isAllowedKeyForBucket(bucketType, key, true)) {
        return jsonResponse(400, { error: "Invalid or disallowed storage key." });
      }
      const uploadUrl = await createPresignedUrl(r2Config, "PUT", key, 600);
      return jsonResponse(200, { uploadUrl, key, expiresIn: 600 });
    }

    if (action === "delete") {
      const key = normalizeS3Key(body.key);
      if (!key || !isAllowedKeyForBucket(bucketType, key, true)) {
        return jsonResponse(400, { error: "Invalid or disallowed storage key." });
      }
      const delResp = await signedR2Request(r2Config, "DELETE", key);
      if (!delResp.ok && delResp.status !== 404) {
        const errText = await delResp.text().catch(() => "");
        return jsonResponse(502, { error: `Failed to delete object (HTTP ${delResp.status}): ${errText}` });
      }
      return jsonResponse(200, { success: true, key });
    }

    return jsonResponse(400, { error: `Unsupported action '${action}'.` });
  } catch (error) {
    console.error("r2-storage error:", error);
    return jsonResponse(500, { error: error instanceof Error ? error.message : "R2 operation failed." });
  }
});
