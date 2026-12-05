import {
  corsHeaders,
  createServiceAdminClient,
  isDeviceBlocked,
  isValidDeviceId,
  jsonResponse,
  normalizeDeviceId,
} from "../_shared/admin-auth.ts";

Deno.serve(async (request: Request) => {
  if (request.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }
  if (request.method !== "POST") {
    return jsonResponse(405, { error: "Method not allowed." });
  }

  let body: {
    channel?: unknown;
    deviceId?: unknown;
    payload?: unknown;
  };
  try {
    body = await request.json();
  } catch {
    return jsonResponse(400, { error: "Invalid request body." });
  }

  const channel = typeof body.channel === "string" ? body.channel.trim() : "";
  const deviceId = normalizeDeviceId(body.deviceId);
  if ((channel !== "game_request" && channel !== "bug_report") || !isValidDeviceId(deviceId)) {
    return jsonResponse(400, { error: "Invalid Discord relay request." });
  }

  const webhookEnvName = channel === "game_request"
    ? "DISCORD_GAME_REQUEST_WEBHOOK_URL"
    : "DISCORD_BUG_REPORT_WEBHOOK_URL";
  const webhookUrl = Deno.env.get(webhookEnvName)?.trim() ?? "";
  if (!webhookUrl || !webhookUrl.startsWith("https://discord.com/api/webhooks/")) {
    console.error(`Missing or invalid webhook secret: ${webhookEnvName}`);
    return jsonResponse(503, { error: "Discord relay webhook is not configured." });
  }

  let admin;
  try {
    admin = createServiceAdminClient();
  } catch (error) {
    console.error("Discord relay setup error:", error);
    return jsonResponse(503, { error: "Server configuration missing." });
  }

  if (await isDeviceBlocked(admin, deviceId)) {
    return jsonResponse(403, { error: "Blocked devices cannot submit reports." });
  }

  const rawPayload = body.payload;
  if (!rawPayload || typeof rawPayload !== "object" || Array.isArray(rawPayload)) {
    return jsonResponse(400, { error: "Invalid webhook payload." });
  }

  const payloadObj = rawPayload as Record<string, unknown>;
  const safePayload: Record<string, unknown> = {
    username: typeof payloadObj.username === "string" && payloadObj.username.trim().length > 0
      ? payloadObj.username.trim().slice(0, 80)
      : (channel === "game_request" ? "HZ Lua Manager Requests" : "HZ Lua Manager Bug Reports"),
    allowed_mentions: channel === "game_request"
      ? { parse: [], roles: ["958992653591117854"] }
      : { parse: [] },
  };

  if (typeof payloadObj.content === "string" && payloadObj.content.trim().length > 0) {
    safePayload.content = payloadObj.content.trim().slice(0, 1900);
  }

  if (Array.isArray(payloadObj.embeds)) {
    safePayload.embeds = payloadObj.embeds.slice(0, 3);
  }

  if (!safePayload.content && !safePayload.embeds) {
    return jsonResponse(400, { error: "Payload must include content or embeds." });
  }

  const endpoint = webhookUrl.includes("?") ? `${webhookUrl}&wait=true` : `${webhookUrl}?wait=true`;
  const discordResponse = await fetch(endpoint, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(safePayload),
  });

  if (!discordResponse.ok) {
    const errText = await discordResponse.text().catch(() => "");
    console.error(`Discord webhook returned HTTP ${discordResponse.status}: ${errText}`);
    return jsonResponse(502, { error: `Discord relay failed (HTTP ${discordResponse.status}).` });
  }

  const discordBody = await discordResponse.json().catch(() => null);
  const messageId = typeof discordBody?.id === "string" ? discordBody.id : "";
  return jsonResponse(200, { success: true, id: messageId });
});
