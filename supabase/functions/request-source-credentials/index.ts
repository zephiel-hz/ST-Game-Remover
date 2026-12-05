import {
  corsHeaders,
  createServiceAdminClient,
  jsonResponse,
  normalizeDeviceId,
  verifyAdminSecretAndDevice,
} from "../_shared/admin-auth.ts";

Deno.serve(async (request: Request) => {
  if (request.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }
  if (request.method !== "POST") {
    return jsonResponse(405, { error: "Method not allowed." });
  }

  let body: {
    action?: unknown;
    deviceId?: unknown;
    hubcapApiKey?: unknown;
    hubcapApiKey1?: unknown;
    hubcapApiKey2?: unknown;
    luaToolsCookie?: unknown;
  };
  try {
    body = await request.json();
  } catch {
    return jsonResponse(400, { error: "Invalid request body." });
  }

  const action = typeof body.action === "string" ? body.action : "";
  const deviceId = normalizeDeviceId(body.deviceId);
  if (!["load", "save"].includes(action) || deviceId.length < 4 || deviceId.length > 256) {
    return jsonResponse(400, { error: "Invalid credential request." });
  }

  let admin;
  try {
    admin = createServiceAdminClient();
  } catch (error) {
    console.error("Request source credential function is missing Supabase configuration:", error);
    return jsonResponse(503, { error: "Credential service is not configured." });
  }

  const adminAuth = await verifyAdminSecretAndDevice(request, admin, deviceId);
  if (!adminAuth.ok) {
    return adminAuth.response;
  }

  if (action === "load") {
    const { data, error } = await admin
      .from("request_source_credentials")
      .select("key,value")
      .in("key", [
        "hubcap_api_key",
        "hubcap_api_key_1",
        "hubcap_api_key_2",
        "lua_tools_cookie",
      ]);

    if (error) {
      console.error("Could not load request source credentials:", error.message);
      return jsonResponse(503, { error: "Could not load request source credentials." });
    }

    const values = new Map((data ?? []).map((row) => [row.key, row.value]));
    const primaryHubcapApiKey = values.get("hubcap_api_key_1") ??
      values.get("hubcap_api_key") ?? "";
    return jsonResponse(200, {
      hubcapApiKey: values.get("hubcap_api_key") || primaryHubcapApiKey,
      hubcapApiKey1: primaryHubcapApiKey,
      hubcapApiKey2: values.get("hubcap_api_key_2") ?? "",
      luaToolsCookie: values.get("lua_tools_cookie") ?? "",
    });
  }

  const hasDualHubcapKeys =
    Object.prototype.hasOwnProperty.call(body, "hubcapApiKey1") ||
    Object.prototype.hasOwnProperty.call(body, "hubcapApiKey2");
  const hubcapApiKey1 = hasDualHubcapKeys ? body.hubcapApiKey1 : body.hubcapApiKey;
  const hubcapApiKey2 = hasDualHubcapKeys ? body.hubcapApiKey2 : undefined;
  const luaToolsCookie = body.luaToolsCookie;
  if (typeof hubcapApiKey1 !== "string" ||
    hasDualHubcapKeys && typeof hubcapApiKey2 !== "string" ||
    typeof luaToolsCookie !== "string" ||
    hubcapApiKey1.length > 16384 ||
    typeof hubcapApiKey2 === "string" && hubcapApiKey2.length > 16384 ||
    luaToolsCookie.length > 16384 ||
    /[\r\n]/.test(hubcapApiKey1) ||
    typeof hubcapApiKey2 === "string" && /[\r\n]/.test(hubcapApiKey2)) {
    return jsonResponse(400, { error: "Invalid credential values." });
  }

  const now = new Date().toISOString();
  const rows = [
    {
      key: "hubcap_api_key",
      value: hubcapApiKey1,
      updated_at: now,
      updated_by_device_id: deviceId,
    },
    {
      key: "hubcap_api_key_1",
      value: hubcapApiKey1,
      updated_at: now,
      updated_by_device_id: deviceId,
    },
    {
      key: "lua_tools_cookie",
      value: luaToolsCookie,
      updated_at: now,
      updated_by_device_id: deviceId,
    },
  ];
  if (hasDualHubcapKeys) {
    if (typeof hubcapApiKey2 !== "string") {
      return jsonResponse(400, { error: "Invalid credential values." });
    }
    rows.push({
      key: "hubcap_api_key_2",
      value: hubcapApiKey2,
      updated_at: now,
      updated_by_device_id: deviceId,
    });
  }

  const { error } = await admin
    .from("request_source_credentials")
    .upsert(rows, { onConflict: "key" });

  if (error) {
    console.error("Could not save request source credentials:", error.message);
    return jsonResponse(503, { error: "Could not save request source credentials." });
  }

  return jsonResponse(200, { saved: true });
});
