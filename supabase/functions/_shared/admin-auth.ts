import { createClient, type SupabaseClient } from "npm:@supabase/supabase-js@2";

export const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, apikey, content-type, x-admin-secret, x-device-id",
  "Access-Control-Allow-Methods": "POST, OPTIONS",
};

export const jsonResponse = (status: number, body: Record<string, unknown>) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { ...corsHeaders, "Content-Type": "application/json" },
  });

export function createServiceAdminClient(): SupabaseClient {
  const supabaseUrl = Deno.env.get("SUPABASE_URL");
  const serviceRoleKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY");
  if (!supabaseUrl || !serviceRoleKey) {
    throw new Error("Missing SUPABASE_URL or SUPABASE_SERVICE_ROLE_KEY environment variable.");
  }

  return createClient(supabaseUrl, serviceRoleKey, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
}

export function normalizeDeviceId(value: unknown): string {
  return typeof value === "string" ? value.trim() : "";
}

export function isValidDeviceId(deviceId: string): boolean {
  return deviceId.length >= 4 && deviceId.length <= 256;
}

export async function isDeviceBlocked(admin: SupabaseClient, deviceId: string): Promise<boolean> {
  if (!isValidDeviceId(deviceId)) return true;
  const { data, error } = await admin
    .from("blocked_devices")
    .select("id")
    .eq("device_id", deviceId)
    .maybeSingle();

  if (error) {
    console.error("Failed to verify blocked_devices:", error.message);
    return true;
  }
  return Boolean(data);
}

export async function isDeviceTokenActive(admin: SupabaseClient, deviceId: string): Promise<boolean> {
  if (!isValidDeviceId(deviceId)) return false;
  const { data, error } = await admin.rpc("check_device_token_active", { p_device_id: deviceId });
  if (error) {
    console.error("Failed to verify device token status:", error.message);
    return false;
  }
  return Boolean((data as { is_active?: boolean } | null)?.is_active);
}

function timingSafeEqual(a: string, b: string): boolean {
  const enc = new TextEncoder();
  const ab = enc.encode(a);
  const bb = enc.encode(b);
  if (ab.length !== bb.length) return false;
  let diff = 0;
  for (let i = 0; i < ab.length; i++) {
    diff |= ab[i] ^ bb[i];
  }
  return diff === 0;
}

export async function verifyAdminSecretAndDevice(
  request: Request,
  admin: SupabaseClient,
  deviceId: string,
): Promise<{ ok: true } | { ok: false; response: Response }> {
  const expectedSecret = Deno.env.get("ADMIN_API_SECRET")?.trim() ?? "";
  if (!expectedSecret) {
    console.error("ADMIN_API_SECRET is not configured in Supabase secrets.");
    return { ok: false, response: jsonResponse(503, { error: "Admin authentication is not configured on the server." }) };
  }

  const providedSecret = (request.headers.get("x-admin-secret") ?? "").trim();
  if (!providedSecret || !timingSafeEqual(providedSecret, expectedSecret)) {
    return { ok: false, response: jsonResponse(401, { error: "Invalid or missing admin passphrase." }) };
  }

  if (!isValidDeviceId(deviceId)) {
    return { ok: false, response: jsonResponse(400, { error: "Invalid device identifier." }) };
  }

  if (await isDeviceBlocked(admin, deviceId)) {
    return { ok: false, response: jsonResponse(403, { error: "Device is blocked." }) };
  }

  const { data: profile, error: profileError } = await admin
    .from("user_profiles")
    .select("level")
    .eq("device_id", deviceId)
    .maybeSingle();

  if (profileError) {
    console.error("Failed to verify administrator profile:", profileError.message);
    return { ok: false, response: jsonResponse(503, { error: "Could not verify administrator profile." }) };
  }

  if (!profile || profile.level !== 0) {
    return { ok: false, response: jsonResponse(403, { error: "Administrator access (Level 0) is required." }) };
  }

  return { ok: true };
}
