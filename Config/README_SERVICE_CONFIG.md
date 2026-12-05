# Service Configuration

Konfigurasi publik aplikasi desktop disimpan di:

- `Config/service-config.public.json` (hanya berisi `Supabase.Url`, `Supabase.AnonKey`, dan `Supabase.StorageBucketName`, ikut disalin ke folder output build/publish).

## Kredensial Rahasia (Server Only)

Seluruh kredensial sensitif **tidak boleh** dimasukkan ke `Config/service-config.public.json` atau disalin ke folder build/publish:

- `SUPABASE_SERVICE_ROLE_KEY`
- `ADMIN_API_SECRET`
- `R2_ENDPOINT`, `R2_ACCESS_KEY`, `R2_SECRET_KEY`, `R2_BUCKET`
- `ONLINEFIX_R2_ENDPOINT`, `ONLINEFIX_R2_ACCESS_KEY`, `ONLINEFIX_R2_SECRET_KEY`, `ONLINEFIX_R2_BUCKET`
- `DISCORD_GAME_REQUEST_WEBHOOK_URL`, `DISCORD_BUG_REPORT_WEBHOOK_URL`

Semua nilai tersebut wajib dikonfigurasi melalui **Supabase Edge Function Secrets** (`supabase secrets set`).
