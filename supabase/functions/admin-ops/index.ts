import {
  corsHeaders,
  createServiceAdminClient,
  jsonResponse,
  normalizeDeviceId,
  verifyAdminSecretAndDevice,
} from "../_shared/admin-auth.ts";

function formatFileSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GB`;
}

async function listFolderPaths(
  admin: ReturnType<typeof createServiceAdminClient>,
  bucket: string,
  prefix: string,
): Promise<string[]> {
  const cleanPrefix = prefix.replace(/^\/+|\/+$/g, "");
  const results: string[] = [];

  const { data, error } = await admin.storage.from(bucket).list(cleanPrefix, { limit: 1000 });
  if (!error && data && data.length > 0) {
    for (const item of data) {
      if (!item.name || item.name.endsWith("/") || item.id === null) continue;
      const fullPath = cleanPrefix ? `${cleanPrefix}/${item.name}` : item.name;
      results.push(fullPath);
    }
    return results;
  }

  const { data: rpcData } = await admin.rpc("list_bucket_files", { bucket_name: bucket });
  if (Array.isArray(rpcData)) {
    const matchPrefix = cleanPrefix ? `${cleanPrefix}/` : "";
    for (const row of rpcData) {
      const name = typeof row?.name === "string" ? row.name : "";
      if (!name || name.endsWith("/")) continue;
      if (!matchPrefix || name.toLowerCase().startsWith(matchPrefix.toLowerCase())) {
        results.push(name);
      }
    }
  }
  return results;
}

async function folderHasManifest(
  admin: ReturnType<typeof createServiceAdminClient>,
  bucket: string,
  appId: number,
): Promise<boolean> {
  const paths = await listFolderPaths(admin, bucket, `${appId}/`);
  return paths.some((p) => p.toLowerCase().endsWith(".manifest"));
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
  const deviceId = normalizeDeviceId(body.deviceId);

  let admin;
  try {
    admin = createServiceAdminClient();
  } catch (error) {
    console.error("admin-ops init error:", error);
    return jsonResponse(503, { error: "Admin service is not configured." });
  }

  const auth = await verifyAdminSecretAndDevice(request, admin, deviceId);
  if (!auth.ok) return auth.response;

  const supabaseUrl = Deno.env.get("SUPABASE_URL")?.replace(/\/+$/, "") ?? "";
  const bucket = (typeof body.bucketName === "string" && body.bucketName.trim())
    ? body.bucketName.trim()
    : (Deno.env.get("SUPABASE_STORAGE_BUCKET_NAME")?.trim() || "hzmanifest");

  try {
    switch (action) {
      case "verify-session":
        return jsonResponse(200, { ok: true });

      case "list-tokens": {
        const { data, error } = await admin
          .from("device_tokens")
          .select("*")
          .order("created_at", { ascending: false })
          .limit(1000);
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { tokens: data ?? [] });
      }

      case "toggle-token": {
        const token = typeof body.token === "string" ? body.token.trim() : "";
        const isActive = Boolean(body.isActive);
        if (!token) return jsonResponse(400, { error: "Token is required." });

        const { error } = await admin
          .from("device_tokens")
          .update({ is_active: isActive })
          .eq("token", token);
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { success: true });
      }

      case "unbind-device": {
        const token = typeof body.token === "string" ? body.token.trim() : "";
        const targetDeviceId = typeof body.targetDeviceId === "string" ? body.targetDeviceId.trim() : "";
        if (!token || !targetDeviceId) return jsonResponse(400, { error: "Token and targetDeviceId are required." });

        const { data: row, error: fetchErr } = await admin
          .from("device_tokens")
          .select("device_id, device_ids")
          .eq("token", token)
          .maybeSingle();
        if (fetchErr || !row) return jsonResponse(404, { error: "Token not found." });

        const bound: string[] = [];
        if (row.device_id) bound.push(row.device_id);
        for (const d of (row.device_ids ?? [])) {
          if (d && !bound.some((x) => x.toLowerCase() === String(d).toLowerCase())) {
            bound.push(String(d));
          }
        }
        const remaining = bound.filter((d) => d.toLowerCase() !== targetDeviceId.toLowerCase());

        const patch = remaining.length === 0
          ? { device_id: null, device_ids: [], verified_at: null }
          : { device_id: remaining[0], device_ids: remaining };

        const { error: updateErr } = await admin
          .from("device_tokens")
          .update(patch)
          .eq("token", token);
        if (updateErr) return jsonResponse(500, { error: updateErr.message });
        return jsonResponse(200, { success: true });
      }

      case "list-blocked": {
        const { data, error } = await admin
          .from("blocked_devices")
          .select("*")
          .order("created_at", { ascending: false });
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { blocked: data ?? [] });
      }

      case "block-device": {
        const targetDeviceId = typeof body.targetDeviceId === "string" ? body.targetDeviceId.trim() : "";
        const reason = typeof body.reason === "string" ? body.reason.trim() : "Blocked by Administrator";
        const blockedBy = typeof body.blockedBy === "string" ? body.blockedBy.trim() : "Administrator";
        const token = typeof body.token === "string" ? body.token.trim() : "";
        if (!targetDeviceId) return jsonResponse(400, { error: "targetDeviceId is required." });

        const { error: blockErr } = await admin
          .from("blocked_devices")
          .upsert({ device_id: targetDeviceId, reason, blocked_by: blockedBy }, { onConflict: "device_id" });
        if (blockErr) return jsonResponse(500, { error: blockErr.message });

        if (token) {
          const { data: row } = await admin
            .from("device_tokens")
            .select("device_id, device_ids")
            .eq("token", token)
            .maybeSingle();
          if (row) {
            const bound: string[] = [];
            if (row.device_id) bound.push(row.device_id);
            for (const d of (row.device_ids ?? [])) {
              if (d && !bound.some((x) => x.toLowerCase() === String(d).toLowerCase())) {
                bound.push(String(d));
              }
            }
            const remaining = bound.filter((d) => d.toLowerCase() !== targetDeviceId.toLowerCase());
            const patch = remaining.length === 0
              ? { device_id: null, device_ids: [], verified_at: null }
              : { device_id: remaining[0], device_ids: remaining };
            await admin.from("device_tokens").update(patch).eq("token", token);
          }
        }
        return jsonResponse(200, { success: true });
      }

      case "unblock-device": {
        const blockedId = Number(body.blockedId);
        if (!Number.isInteger(blockedId) || blockedId <= 0) {
          return jsonResponse(400, { error: "Valid blockedId is required." });
        }
        const { error } = await admin.from("blocked_devices").delete().eq("id", blockedId);
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { success: true });
      }

      case "list-users": {
        const { data, error } = await admin
          .from("user_profiles")
          .select("*")
          .order("created_at", { ascending: false })
          .limit(1000);
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { users: data ?? [] });
      }

      case "update-user": {
        const userId = Number(body.userId);
        if (!Number.isInteger(userId) || userId <= 0) {
          return jsonResponse(400, { error: "Valid userId is required." });
        }
        const patch: Record<string, unknown> = {};
        if (Object.prototype.hasOwnProperty.call(body, "level")) {
          const level = Number(body.level);
          if (!Number.isInteger(level) || level < 0 || level > 10) {
            return jsonResponse(400, { error: "Invalid level." });
          }
          patch.level = level;
        }
        if (Object.prototype.hasOwnProperty.call(body, "avatar_url")) {
          patch.avatar_url = body.avatar_url === null ? null : String(body.avatar_url);
        }
        if (Object.prototype.hasOwnProperty.call(body, "bio")) {
          patch.bio = String(body.bio ?? "");
        }
        if (Object.keys(patch).length === 0) {
          return jsonResponse(400, { error: "No update fields supplied." });
        }

        const { error } = await admin.from("user_profiles").update(patch).eq("id", userId);
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { success: true });
      }

      case "delete-user": {
        const userId = Number(body.userId);
        if (!Number.isInteger(userId) || userId <= 0) {
          return jsonResponse(400, { error: "Valid userId is required." });
        }
        const { data, error } = await admin
          .from("user_profiles")
          .delete()
          .eq("id", userId)
          .select("id");
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { deletedCount: data?.length ?? 0 });
      }

      case "save-sidebar-visibility": {
        const value = typeof body.value === "string" ? body.value : "";
        const description = typeof body.description === "string"
          ? body.description
          : "Global visibility settings for user-facing sidebar feature buttons.";
        if (!value) return jsonResponse(400, { error: "Visibility value JSON is required." });

        const { error } = await admin
          .from("app_remote_config")
          .upsert({ key: "sidebar_feature_visibility", value, description }, { onConflict: "key" });
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { success: true });
      }

      case "delete-manifest-package": {
        const appId = Number(body.appId);
        const deleteDb = body.deleteDb !== false;
        const deleteStorage = body.deleteStorage !== false;
        if (!Number.isInteger(appId) || appId <= 0) {
          return jsonResponse(400, { error: "Valid appId is required." });
        }

        if (deleteDb) {
          const { error: delManifestErr } = await admin
            .from("hzmanifest_files")
            .delete()
            .eq("app_id", appId);
          if (delManifestErr) return jsonResponse(500, { error: delManifestErr.message });

          await admin.from("games_dlc").delete().eq("game_app_id", appId);
        }

        let deletedStorageCount = 0;
        if (deleteStorage) {
          const paths = await listFolderPaths(admin, bucket, `${appId}/`);
          if (paths.length > 0) {
            for (let i = 0; i < paths.length; i += 50) {
              await admin.storage.from(bucket).remove(paths.slice(i, i + 50));
            }
            deletedStorageCount = paths.length;
          }
        }
        return jsonResponse(200, { success: true, deletedStorageCount });
      }

      case "list-bucket": {
        const prefix = typeof body.prefix === "string" ? body.prefix : "";
        const files = await listFolderPaths(admin, bucket, prefix);
        return jsonResponse(200, { files });
      }

      case "delete-storage-folder": {
        const appId = Number(body.appId);
        if (!Number.isInteger(appId) || appId <= 0) {
          return jsonResponse(400, { error: "Valid appId is required." });
        }
        const paths = await listFolderPaths(admin, bucket, `${appId}/`);
        let deletedCount = 0;
        for (let i = 0; i < paths.length; i += 50) {
          const batch = paths.slice(i, i + 50);
          const { error: remErr } = await admin.storage.from(bucket).remove(batch);
          if (remErr) return jsonResponse(500, { error: remErr.message, deletedCount });
          deletedCount += batch.length;
        }
        return jsonResponse(200, { success: true, deletedCount });
      }

      case "upload-storage-file": {
        const appId = Number(body.appId);
        const fileName = typeof body.fileName === "string"
          ? body.fileName.trim().replace(/[\\/]/g, "")
          : "";
        const contentBase64 = typeof body.contentBase64 === "string" ? body.contentBase64 : "";
        if (!Number.isInteger(appId) || appId <= 0 || !fileName || !contentBase64) {
          return jsonResponse(400, { error: "Valid appId, fileName, and contentBase64 are required." });
        }
        if (fileName.includes("..")) {
          return jsonResponse(400, { error: "Invalid fileName." });
        }
        const bytes = Uint8Array.from(atob(contentBase64), (c) => c.charCodeAt(0));
        const storagePath = `${appId}/${fileName}`;
        const { error: upErr } = await admin.storage
          .from(bucket)
          .upload(storagePath, bytes, { upsert: true, contentType: "application/octet-stream" });
        if (upErr) return jsonResponse(500, { error: upErr.message });

        // Any game containing .manifest files must remain version-locked.
        if (fileName.toLowerCase().endsWith(".manifest")) {
          await admin
            .from("hzmanifest_files")
            .update({ is_version_locked: true })
            .eq("app_id", appId);
        }
        return jsonResponse(200, { success: true, path: storagePath, size: bytes.length });
      }

      case "set-version-lock": {
        const appId = Number(body.appId);
        if (!Number.isInteger(appId) || appId <= 0 || typeof body.isVersionLocked !== "boolean") {
          return jsonResponse(400, { error: "Valid appId and boolean isVersionLocked are required." });
        }

        const hasManifest = await folderHasManifest(admin, bucket, appId);
        if (!body.isVersionLocked && hasManifest) {
          return jsonResponse(409, {
            error: "Cannot unlock version while .manifest file(s) exist in storage. Delete the .manifest file(s) first.",
            hasManifest: true,
          });
        }

        const { error: lockErr } = await admin
          .from("hzmanifest_files")
          .update({ is_version_locked: body.isVersionLocked })
          .eq("app_id", appId);
        if (lockErr) return jsonResponse(500, { error: lockErr.message });

        return jsonResponse(200, {
          success: true,
          isVersionLocked: body.isVersionLocked,
          hasManifest,
        });
      }

      case "update-catalog-metadata": {
        const appId = Number(body.appId);
        const totalBytes = Number(body.totalBytes);
        if (!Number.isInteger(appId) || appId <= 0 || !Number.isFinite(totalBytes) || totalBytes < 0) {
          return jsonResponse(400, { error: "Valid appId and totalBytes are required." });
        }
        const hasManifest = await folderHasManifest(admin, bucket, appId);
        const mainFileUrl = `${supabaseUrl}/storage/v1/object/public/${bucket}/${appId}/${appId}.lua`;
        const payload: Record<string, unknown> = {
          file_size: formatFileSize(totalBytes),
          storage_type: "folder",
          folder_path: `${appId}/`,
          file_name: `${appId}.lua`,
          url: mainFileUrl,
          created_at: new Date().toISOString(),
        };
        if (hasManifest) {
          payload.is_version_locked = true;
        }
        const { error: patchErr } = await admin
          .from("hzmanifest_files")
          .update(payload)
          .eq("app_id", appId);
        if (patchErr) return jsonResponse(500, { error: patchErr.message });
        return jsonResponse(200, { success: true, isVersionLocked: hasManifest ? true : undefined });
      }

      case "register-manifest-folder": {
        const appId = Number(body.appId);
        const totalBytes = Number(body.totalBytes);
        const gameName = typeof body.gameName === "string" && body.gameName.trim()
          ? body.gameName.trim()
          : `AppID ${appId}`;
        if (!Number.isInteger(appId) || appId <= 0 || !Number.isFinite(totalBytes) || totalBytes < 0) {
          return jsonResponse(400, { error: "Valid appId and totalBytes are required." });
        }
        const hasManifest = await folderHasManifest(admin, bucket, appId);
        const mainFileUrl = `${supabaseUrl}/storage/v1/object/public/${bucket}/${appId}/${appId}.lua`;
        const dbRecord: Record<string, unknown> = {
          app_id: appId,
          file_name: `${appId}.lua`,
          name: gameName,
          description: typeof body.description === "string" ? body.description : "",
          genre: typeof body.genre === "string" ? body.genre : "",
          url: mainFileUrl,
          file_size: formatFileSize(totalBytes),
          is_adult: body.isAdult ? "true" : "false",
          download_count: 0,
          minimum_requirements: typeof body.minimumRequirements === "string" ? body.minimumRequirements : "",
          recommended_requirements: typeof body.recommendedRequirements === "string" ? body.recommendedRequirements : "",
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
          const { error: patchErr } = await admin.from("hzmanifest_files").update(dbRecord).eq("app_id", appId);
          if (patchErr) return jsonResponse(500, { error: patchErr.message });
        } else {
          dbRecord.is_version_locked = hasManifest;
          const { error: insertErr } = await admin.from("hzmanifest_files").insert(dbRecord);
          if (insertErr) return jsonResponse(500, { error: insertErr.message });
        }
        return jsonResponse(200, { success: true, gameName });
      }

      case "patch-manifest-record": {
        const recordId = Number(body.recordId);
        const name = typeof body.name === "string" ? body.name : "";
        const description = typeof body.description === "string" ? body.description : "";
        const genre = typeof body.genre === "string" ? body.genre : "";
        if (!Number.isInteger(recordId) || recordId <= 0 || !name) {
          return jsonResponse(400, { error: "Valid recordId and name are required." });
        }
        const { error: patchErr } = await admin
          .from("hzmanifest_files")
          .update({ name, description, genre })
          .eq("id", recordId);
        if (patchErr) return jsonResponse(500, { error: patchErr.message });
        return jsonResponse(200, { success: true });
      }

      case "publish-broadcast": {
        const rawTitle = typeof body.title === "string" ? body.title.trim() : "";
        const title = rawTitle || "📢 System Announcement";
        const message = typeof body.message === "string" ? body.message.trim() : "";
        if (!message) {
          return jsonResponse(400, { error: "Announcement message content cannot be empty." });
        }

        const { error: delErr } = await admin
          .from("community_messages")
          .delete()
          .eq("device_id", "SYSTEM_BROADCAST");
        if (delErr) return jsonResponse(500, { error: delErr.message });

        const { data, error: insErr } = await admin
          .from("community_messages")
          .insert({
            device_id: "SYSTEM_BROADCAST",
            sender_name: title,
            message,
            level: 0,
          })
          .select("*")
          .single();
        if (insErr) return jsonResponse(500, { error: insErr.message });

        return jsonResponse(200, { success: true, announcement: data });
      }

      case "delete-broadcast": {
        const { data, error } = await admin
          .from("community_messages")
          .delete()
          .eq("device_id", "SYSTEM_BROADCAST")
          .select("id");
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { success: true, deletedCount: data?.length ?? 0 });
      }

      case "ping-storage": {
        const { error } = await admin.storage.listBuckets();
        if (error) return jsonResponse(500, { error: error.message });
        return jsonResponse(200, { ok: true });
      }

      default:
        return jsonResponse(400, { error: `Unsupported action '${action}'.` });
    }
  } catch (error) {
    console.error("admin-ops error:", error);
    return jsonResponse(500, { error: error instanceof Error ? error.message : "Admin operation failed." });
  }
});
