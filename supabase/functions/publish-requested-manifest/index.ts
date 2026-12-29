import {
  corsHeaders,
  createServiceAdminClient,
  isDeviceBlocked,
  isDeviceTokenActive,
  isValidDeviceId,
  jsonResponse,
  normalizeDeviceId,
} from "../_shared/admin-auth.ts";

function formatFileSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GB`;
}

function stripHtmlTags(input: string): string {
  if (!input) return "";
  return input
    .replaceAll("<br>", "\n")
    .replaceAll("<br/>", "\n")
    .replaceAll("<br />", "\n")
    .replaceAll("</li>", "\n")
    .replace(/<[^>]+>/g, " ")
    .replace(/\s+/g, " ")
    .trim();
}

async function fetchSteamMetadata(appId: number, fallbackGameName: string) {
  let name = fallbackGameName || `AppID ${appId}`;
  let description = "";
  let genre = "";
  let minimumRequirements = "";
  let recommendedRequirements = "";
  let isAdult = false;

  try {
    const resp = await fetch(`https://store.steampowered.com/api/appdetails?appids=${appId}&cc=US&l=english`);
    if (resp.ok) {
      const json = await resp.json();
      const entry = json?.[String(appId)];
      if (entry?.success && entry?.data) {
        const d = entry.data;
        if (typeof d.name === "string" && d.name.trim()) name = d.name.trim();
        if (typeof d.short_description === "string") description = stripHtmlTags(d.short_description);
        if (Array.isArray(d.genres)) {
          genre = d.genres
            .map((g: { description?: string }) => g?.description ?? "")
            .filter((x: string) => x.length > 0)
            .join(", ");
        }
        if (d.pc_requirements && typeof d.pc_requirements === "object") {
          if (typeof d.pc_requirements.minimum === "string") {
            minimumRequirements = stripHtmlTags(d.pc_requirements.minimum);
          }
          if (typeof d.pc_requirements.recommended === "string") {
            recommendedRequirements = stripHtmlTags(d.pc_requirements.recommended);
          }
        }
        const age = Number(d.required_age ?? 0);
        if (age >= 18) isAdult = true;
      }
    }
  } catch (err) {
    console.warn("Steam Store metadata fetch warning:", err);
  }

  return { name, description, genre, minimumRequirements, recommendedRequirements, isAdult };
}

Deno.serve(async (request: Request) => {
  if (request.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }
  if (request.method !== "POST") {
    return jsonResponse(405, { error: "Method not allowed." });
  }

  let body: {
    appId?: unknown;
    deviceId?: unknown;
    isDenuvo?: unknown;
    fallbackGameName?: unknown;
    files?: unknown;
  };
  try {
    body = await request.json();
  } catch {
    return jsonResponse(400, { error: "Invalid request body." });
  }

  const appId = Number(body.appId);
  const deviceId = normalizeDeviceId(body.deviceId);
  const isDenuvo = Boolean(body.isDenuvo);
  const fallbackGameName = typeof body.fallbackGameName === "string" ? body.fallbackGameName.trim() : "";

  if (!Number.isInteger(appId) || appId <= 0 || !isValidDeviceId(deviceId)) {
    return jsonResponse(400, { error: "Valid appId and deviceId are required." });
  }

  if (!Array.isArray(body.files) || body.files.length === 0 || body.files.length > 40) {
    return jsonResponse(400, { error: "Between 1 and 40 manifest files are required." });
  }

  let admin;
  try {
    admin = createServiceAdminClient();
  } catch (error) {
    console.error("publish-requested-manifest setup error:", error);
    return jsonResponse(503, { error: "Manifest publishing service is not configured." });
  }

  if (await isDeviceBlocked(admin, deviceId)) {
    return jsonResponse(403, { error: "Device is blocked." });
  }

  if (!(await isDeviceTokenActive(admin, deviceId))) {
    return jsonResponse(403, { error: "An active verified device token is required." });
  }

  const supabaseUrl = Deno.env.get("SUPABASE_URL")?.replace(/\/+$/, "") ?? "";
  const bucket = Deno.env.get("SUPABASE_STORAGE_BUCKET_NAME")?.trim() || "hzmanifest";

  const validatedFiles: Array<{ fileName: string; bytes: Uint8Array }> = [];
  let totalBytes = 0;

  for (const item of body.files) {
    const rawName = typeof item?.fileName === "string" ? item.fileName.trim().replace(/[\\/]/g, "") : "";
    const contentBase64 = typeof item?.contentBase64 === "string" ? item.contentBase64 : "";
    if (!rawName || rawName.includes("..") || !contentBase64) {
      return jsonResponse(400, { error: "Invalid file payload." });
    }

    const lower = rawName.toLowerCase();
    const allowedExt = isDenuvo
      ? (lower.endsWith(".lua") || lower.endsWith(".manifest"))
      : lower.endsWith(".lua");
    if (!allowedExt) {
      continue;
    }

    const bytes = Uint8Array.from(atob(contentBase64), (c) => c.charCodeAt(0));
    if (bytes.length === 0 || bytes.length > 10 * 1024 * 1024) {
      return jsonResponse(400, { error: `File '${rawName}' exceeds allowed size.` });
    }
    totalBytes += bytes.length;
    if (totalBytes > 32 * 1024 * 1024) {
      return jsonResponse(400, { error: "Total request payload exceeds 32 MB." });
    }
    validatedFiles.push({ fileName: rawName, bytes });
  }

  if (validatedFiles.length === 0) {
    return jsonResponse(400, { error: "No eligible .lua or .manifest files to publish." });
  }

  for (const file of validatedFiles) {
    const storagePath = `${appId}/${file.fileName}`;
    const { error: uploadErr } = await admin.storage
      .from(bucket)
      .upload(storagePath, file.bytes, { upsert: true, contentType: "application/octet-stream" });

    if (uploadErr) {
      console.error(`Failed to upload ${storagePath}:`, uploadErr.message);
      return jsonResponse(502, { error: `Failed to upload '${file.fileName}': ${uploadErr.message}` });
    }
  }

  const steam = await fetchSteamMetadata(appId, fallbackGameName);
  const mainFileUrl = `${supabaseUrl}/storage/v1/object/public/${bucket}/${appId}/${appId}.lua`;
  const hasManifest = validatedFiles.some((f) => f.fileName.toLowerCase().endsWith(".manifest"));

  const dbRecord: Record<string, unknown> = {
    app_id: appId,
    file_name: `${appId}.lua`,
    name: steam.name,
    description: steam.description,
    genre: steam.genre,
    url: mainFileUrl,
    file_size: formatFileSize(totalBytes),
    is_adult: steam.isAdult ? "true" : "false",
    download_count: 0,
    minimum_requirements: steam.minimumRequirements,
    recommended_requirements: steam.recommendedRequirements,
    storage_type: "folder",
    folder_path: `${appId}/`,
    created_at: new Date().toISOString(),
  };

  const { data: existing } = await admin
    .from("hzmanifest_files")
    .select("id")
    .eq("app_id", appId)
    .limit(1)
    .maybeSingle();

  if (existing) {
    if (hasManifest) dbRecord.is_version_locked = true;
    const { error: patchErr } = await admin
      .from("hzmanifest_files")
      .update(dbRecord)
      .eq("app_id", appId);
    if (patchErr) {
      return jsonResponse(500, { error: `Failed to update catalog record: ${patchErr.message}` });
    }
  } else {
    dbRecord.is_version_locked = hasManifest;
    const { error: insertErr } = await admin
      .from("hzmanifest_files")
      .insert(dbRecord);
    if (insertErr) {
      return jsonResponse(500, { error: `Failed to save catalog record: ${insertErr.message}` });
    }
  }

  return jsonResponse(200, {
    success: true,
    gameName: steam.name,
    totalBytes,
  });
});
