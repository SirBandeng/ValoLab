# ValoLab — Blueprint & Fokus Utama

## Tujuan Akhir
Mengatasi inkonsistensi rank Gold–Platinum akibat perbedaan mood, ketegangan tangan, dan disiplin movement—berbasis data terukur (bukan tebak-tebakan), lalu bertahap ke latihan mekanik & gamesense.

## Profil Pengguna Awal
- Mouse: Wired Shaga X | Nominal DPI: 1200 (akan divalidasi via Ruler Test)
- Sensitivitas Awal: 0.35 (420 eDPI | 31.10 cm/360° | 15.55 cm/180°)
- Grip & Aiming: Claw Grip, Wrist Aiming | Alas: Deskmat

## Batasan Wajib (Guardrails)
1. **100% Standalone (Aman Vanguard):** Dilarang membaca memori Valorant, injeksi overlay ke game, atau automasi input.
2. **Tanpa Game Engine & Tanpa Asset 3D:** Geometri prosedural murni (C# + Raylib-cs), ringan, UI gelap low-glare.
3. **1 Baseline Sens Terkunci:** Tidak mengganti sens harian sesuai mood; tes harian dipakai untuk menentukan resep warmup / readiness.

## Peta Jalan
- [x] **M1 — 3D Arena & Core Math (Sekarang):** Kamera 1:1 Valorant (HFOV 103°, yaw 0.07°/count), target sudut kepala akurat, telemetri dasar (overshoot, TTK, akurasi).
- [x] **M2 — Ruler Test & Input Layer:** Validasi DPI efektif asli Shaga X + abstraksi input untuk evaluasi Win32 `WM_INPUT`.
- [x] **M3 — Blind A/B/C Calibration (3 Hari):** Uji acak tanpa menampilkan angka sens (`240–480 eDPI`), skor komposit objektif, kunci 1 Anchor Sens.
- [x] **M4 — SQLite + UI Dashboard (rlImGui):** Daily Readiness Check (Hijau/Kuning/Merah) + Log Pasca-Match (<30 detik).
- [x] **Fase 2 — Movement & Deadzoning Trainer:** Kurva akselerasi/deselerasi A/D + indikator kecepatan & ritme strafe-burst.
- [ ] **Fase 3 — Gamesense & Review Companion:** Micro-quiz skenario + checklist evaluasi untuk fitur Replay Valorant.