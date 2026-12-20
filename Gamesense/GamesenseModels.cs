using System;
using System.Collections.Generic;
using System.Linq;

namespace ValoLab.Gamesense;

public enum GamesenseCategory
{
    ManAdvantage,
    PostPlant,
    Economy,
    TimingInfo,
    UtilityTrade,
    MentalReset
}

public sealed record QuizScenario(
    string Id,
    GamesenseCategory Category,
    string ContextTag,
    string SituationBadge,
    string Prompt,
    string[] Options,
    int CorrectIndex,
    string Explanation,
    string CommonTrap,
    string DeathCauseTag);

public sealed record PreparedQuizQuestion(
    QuizScenario Scenario,
    string[] ShuffledOptions,
    int CorrectIndex);

public sealed record QuizAnswerSummary(
    string ScenarioId,
    string Category,
    int SelectedIndex,
    int CorrectIndex,
    double DecisionMs)
{
    public bool IsCorrect => SelectedIndex == CorrectIndex;
}

public sealed record ReplayChecklistItem(
    int BitIndex,
    string Title,
    string Description);

public static class GamesenseCatalog
{
    public static readonly GamesenseCategory[] AllCategories =
    {
        GamesenseCategory.ManAdvantage,
        GamesenseCategory.PostPlant,
        GamesenseCategory.Economy,
        GamesenseCategory.TimingInfo,
        GamesenseCategory.UtilityTrade,
        GamesenseCategory.MentalReset
    };

    public static readonly string[] CommonMaps =
    {
        "Ascent", "Haven", "Bind", "Split",
        "Lotus", "Sunset", "Abyss", "Pearl"
    };

    public static readonly ReplayChecklistItem[] ReplayChecklist =
    {
        new(0, "Crosshair placement tinggi kepala", "Pre-aim sudut umum tanpa melihat lantai atau tembok."),
        new(1, "Berhenti bersih (deadzone) saat menembak", "Tidak menembak sambil jalan atau over-burst panik."),
        new(2, "Disiplin jumlah pemain (tanpa ego-peek)", "Tidak memberi duel 1v1 gratis saat unggul angka."),
        new(3, "Tunggu info / utility sebelum swing", "Tidak dry-peek sudut yang sering dijaga Operator / angle rapat."),
        new(4, "Spacing & siap trade rekan tim", "Berjarak pas supaya kill/kematian langsung bisa di-trade."),
        new(5, "Timing rotasi & keputusan spike masuk akal", "Tidak telat rotasi atau memaksa retake/defuse mustahil.")
    };

    public static readonly IReadOnlyList<QuizScenario> Scenarios = new[]
    {
        // --- Man-Advantage ---
        new QuizScenario(
            "MA-01", GamesenseCategory.ManAdvantage,
            "Defense · Ascent A", "5v3 · 55s · Spike belum turun",
            "Dua musuh baru saja mati di A Main. Rekanmu minta push mencari kill tambahan sementara 3 musuh lain belum terlihat.",
            new[]
            {
                "Push A Main sendiri untuk ambil kill ketiga.",
                "Tahan crossfire pasif di site dan jaga rotasi Mid/B.",
                "Rotasi penuh ke B meninggalkan A kosong.",
                "Buang seluruh utility defensive sekarang supaya aman."
            },
            1,
            "Di kondisi 5v3, waktu dan posisi berpihak padamu. Crossfire pasif memaksa musuh masuk ke setup yang tidak adil.",
            "Ego-peek demi frag tambahan di keunggulan angka adalah penyebab utama round throw di Gold–Plat.",
            "Ego Peek"),

        new QuizScenario(
            "MA-02", GamesenseCategory.ManAdvantage,
            "Attack · Haven C", "4v2 · 32s · Musuh save curiga",
            "Timmu unggul 4v2 dan berhasil masuk C Site dengan spike masih dibawa rekanmu. Satu musuh terlihat sempat mundur ke Garage.",
            new[]
            {
                "Kejar sendiri ke Garage sebelum spike terpasang.",
                "Mencar satu per satu mencari dua musuh terakhir.",
                "Pasang spike rapat, lalu main berpasangan untuk trade.",
                "Lepas spike di tengah site agar umpan kill."
            },
            2,
            "Planting mengunci win condition dan memaksa 2 musuh membuka posisi mereka dalam batas waktu ketat.",
            "Mencari duel 1v1 terpisah mengubah 4v2 menjadi rangkaian duel 50:50 yang berisiko.",
            "Ego Peek"),

        new QuizScenario(
            "MA-03", GamesenseCategory.ManAdvantage,
            "Defense · Bind B", "3v1 · 20s · Spike jatuh di Long",
            "Spike terjatuh di B Long dan hanya 1 musuh tersisa tanpa info lokasi pastinya. Kamu dan dua rekan hidup di sekitar site.",
            new[]
            {
                "Tiga pemain langsung lari ke Long satu per satu.",
                "Satu pegang angle spike dari cover, dua rekan jaga trade/flank.",
                "Keluar ke Hookah sendirian untuk memastikan tidak ada lurker.",
                "Minta semua rekan masuk ke Garden sambil menembak smoke."
            },
            1,
            "Penjagaan spike secara bertumpuk menutup peluang clutch musuh karena waktu sudah terlalu tipis untuk wide clear.",
            "Rekan yang terpisah saat 3v1 sering memberi kill gratis beruntun hingga situasi berbalik 1v1.",
            "Kurang Info"),

        // --- Post-Plant ---
        new QuizScenario(
            "PP-01", GamesenseCategory.PostPlant,
            "Attack · Split A", "2v2 · 22s · Spike terpasang",
            "Spike baru dipasang default di A. Musuh belum menyentuh spike, tapi kamu mendengar satu step di Screens.",
            new[]
            {
                "Wide swing ke Screens untuk mengagetkan musuh.",
                "Tahan cover dan main berdasarkan bunyi tap spike (jiggle/contact).",
                "Lari keluar site menuju Ramp untuk main jauh.",
                "Lempar semua smoke ke badan sendiri lalu spray acak."
            },
            1,
            "Selama spike tidak di-tap, musuh yang justru berpacu dengan waktu. Mengintip tanpa alasan hanya memberi mereka duel gratis.",
            "Panik karena mendengar suara langkah lalu peek duluan sebelum musuh terpaksa defuse.",
            "Ego Peek"),

        new QuizScenario(
            "PP-02", GamesenseCategory.PostPlant,
            "Attack · Lotus C", "1v1 · 18s · HP tinggal 35",
            "Kamu memegang posisi aman di belakang box dalam 1v1 post-plant. Musuh baru men-tap spike sekali lalu langsung diam.",
            new[]
            {
                "Langsung wide swing menembak sambil jalan.",
                "Jiggle cepat untuk info atau tunggu suara half-defuse sebelum duel.",
                "Tunggu penuh sampai detik terakhir tanpa mengecek sama sekali.",
                "Reload pistol meskipun peluru rifle masih 14."
            },
            1,
            "Tap pertama di Gold–Plat sangat sering berupa fake. Cek singkat atau tunggu timing commit mencegah kalah dari bait maupun Ninja defuse.",
            "Langsung commit swing pada tap pertama saat HP rendah membuat musuh mudah menang angle hold.",
            "Bad Aim"),

        new QuizScenario(
            "PP-03", GamesenseCategory.PostPlant,
            "Attack · Sunset B", "3v3 · 15s · Musuh spam smoke",
            "Spike dipasang open untuk B Main. Kamu di belakang site dengan rekan di Market dan satu lagi di B Main.",
            new[]
            {
                "Keluar dari site ke tengah supaya lebih dekat.",
                "Koordinasikan crossfire diam dan ping lokasi spike saat asap turun.",
                "Spray seluruh magazin ke tengah smoke tanpa info.",
                "Tinggalkan spike dan langsung save."
            },
            1,
            "Crossfire B Main + Market menghukum siapa pun yang mencoba stick defuse. Spam peluru berlebihan justru membuka posisimu.",
            "Kehabisan peluru atau terkena spray balik hanya karena menembak membabi buta ke smoke.",
            "Kena Utility"),

        // --- Economy ---
        new QuizScenario(
            "EC-01", GamesenseCategory.Economy,
            "Economy · Round 3", "Kalah Pistol & Eco · Kredit 3.900",
            "Timmu kalah di Round 1 dan 2, tapi mayoritas rekan kini punya 3.800–4.200 kredit, sementara 1 rekan hanya 2.600.",
            new[]
            {
                "Semua pemain paksa full buy tanpa util/armor penuh.",
                "Diskusikan buy serempak (minimal 4 rifle + util) atau eco bersama 1 ronde.",
                "Kamu sendiri beli Vandal + Full Shield meski 3 rekan pakai Classic.",
                "Selalu beli Operator begitu kredit menyentuh 4.700."
            },
            1,
            "Staggered buy membuat tim jarang punya 5 senjata setara di ronde penting. Keputusan tim selalu mengalahkan keputusan egois individu.",
            "Hero-buy sendirian saat rekan eco hampir selalu menghabiskan ekonomi pribadimu tanpa dampak ke skor.",
            "Kurang Info"),

        new QuizScenario(
            "EC-02", GamesenseCategory.Economy,
            "Economy · Save Round", "1v4 · 28s · Full Buy Rifle",
            "Rekanmu seluruhnya gugur di Attack dengan spike belum terpasang. Kamu memegang Vandal + Full Shield di sisi jauh map.",
            new[]
            {
                "Maju dry ke site mencari highlight 1v4.",
                "Mundur aman untuk save rifle agar ekonomi tim stabil di ronde berikut.",
                "Buang senjata ke pojok lalu mati sengaja ke musuh.",
                "Berlari di tengah map menggunakan pisau."
            },
            1,
            "Menyelamatkan rifle senilai 2.900 kredit memberi keunggulan buy jauh lebih besar daripada peluang 1v4 yang sangat kecil.",
            "Memaksakan clutch tidak realistis dengan ekonomi tipis membuat tim kehilangan momentum dua ronde sekaligus.",
            "Ego Peek"),

        // --- Timing & Info ---
        new QuizScenario(
            "TI-01", GamesenseCategory.TimingInfo,
            "Attack · Ascent Mid", "5v5 · 75s · Smoke Mid turun",
            "Smoke musuh menutup Catwalk/Mid. Tidak ada rekan di dekatmu yang punya flash atau recon siap.",
            new[]
            {
                "Langsung jalan menembus smoke sendirian sambil pre-fire asal.",
                "Tahan kontrol area, minta info/util dulu, atau putar ke rekan untuk split.",
                "Melompat keluar smoke sambil berharap musuh meleset.",
                "Diam di spawn selama 40 detik menunggu smoke habis."
            },
            1,
            "Keluar dari smoke tanpa utility menempatkanmu di posisi blind fight melawan musuh yang sudah pre-aim tepi smoke.",
            "Dry-pushing smoke tanpa flash adalah salah satu sumber kematian paling mahal dan mudah dicegah.",
            "Kena Utility"),

        new QuizScenario(
            "TI-02", GamesenseCategory.TimingInfo,
            "Defense · Pearl B", "4v4 · 48s · Sepi di site",
            "Tidak terdengar langkah di B selama 25 detik, tapi belum ada call pasti berapa musuh yang ada di A.",
            new[]
            {
                "Langsung lari pakai pisau melewati Mid menuju A.",
                "Ambil info aman (jiggle/util) atau tahan posisi sampai ada konfirmasi spike.",
                "Flank cepat tanpa mengecek sudut lurk di jalan.",
                "Abandon site B selamanya karena merasa bosan."
            },
            1,
            "Fast-rotate buta sebelum ada konfirmasi spike sangat rentan terkena fake maupun lurker musuh.",
            "Terburu-buru meninggalkan site tanpa info sering memaksa timmu melakukan retake berat di ronde gratis.",
            "Kurang Info"),

        new QuizScenario(
            "TI-03", GamesenseCategory.TimingInfo,
            "Attack · Abyss A", "3v3 · 40s · Angle Operator",
            "Ronde sebelumnya musuh memakai Operator dan sukses mengambil first blood di jalur panjang A Main.",
            new[]
            {
                "Dry-peek jalur yang sama lagi untuk membuktikan aim.",
                "Gunakan jump-spot, smoke/flash, atau hindari jalur panjang sepenuhnya.",
                "Crouch-walk pelan keluar sudut agar akurasi maksimal.",
                "Intip sedikit sambil berhenti penuh di tepi sudut."
            },
            1,
            "Operator sangat diuntungkan oleh target yang lambat atau dry-peek. Informasi murah (jump-spot) dan utility memutus kekuatannya.",
            "Crouch-walk atau peek berulang ke angle Operator memberi musuh tembakan badan yang sangat mudah.",
            "Ego Peek"),

        // --- Utility & Trade ---
        new QuizScenario(
            "UT-01", GamesenseCategory.UtilityTrade,
            "Attack · Haven A", "5v5 · 60s · Entry Duelist siap",
            "Duelist timmu sudah berada di tepi A Long dan memanggil akan dash masuk setelah smoke turun.",
            new[]
            {
                "Tunggu di luar choke sampai duel selesai baru mulai masuk.",
                "Maju tepat di belakang spacing entry agar siap langsung me-trade.",
                "Berlari mendahului entry tanpa flash.",
                "Putar balik ke C sendiri saat tim mulai eksekusi."
            },
            1,
            "Spacing trade yang rapi memastikan meski entry gugur, musuh tidak lolos gratis dan tim tetap menguasai ruang site.",
            "Takut mati lalu berhenti di choke membuat entry mati percuma tanpa peluang trade.",
            "Kurang Info"),

        new QuizScenario(
            "UT-02", GamesenseCategory.UtilityTrade,
            "Defense · Bind A", "4v4 · 50s · Musuh spam utility",
            "Flash dan dart recon masuk ke posisimu di A Short saat kamu sedang menjaga sudut rapat.",
            new[]
            {
                "Tetap tahan angle sambil menembak membabi buta.",
                "Tarik mundur satu langkah ke cover sekunder dan hancurkan recon sebelum re-peek.",
                "Wide swing langsung ke arah 3 musuh tanpa cover.",
                "Reload senjata saat musuh sedang mendorong masuk."
            },
            1,
            "Disiplin anti-utility (fall back lalu reset) membuatmu tetap hidup untuk bertarung di duel yang lebih adil bersama rekan.",
            "Ngoyo menahan sudut saat sudah kena reveal/blind hampir selalu berujung kematian gratis.",
            "Kena Utility"),

        // --- Mental & Movement Discipline ---
        new QuizScenario(
            "MR-01", GamesenseCategory.MentalReset,
            "Ranked · Halftime", "Unggul 10-2 -> 10-6 · Mulai tegang",
            "Setelah unggul jauh 10-2, timmu kalah 4 ronde beruntun karena mulai ego-peek dan tangan terasa lebih kaku.",
            new[]
            {
                "Naikkan sensitivitas mouse supaya terasa lebih cepat.",
                "Tarik napas 20 detik, reset ke protokol dasar (trade, crossfire, deadzone), dan fokus 1 ronde.",
                "Paksa duel lebih agresif di ronde berikutnya untuk membuktikan diri.",
                "Matikan komunikasi tim seluruhnya."
            },
            1,
            "Perubahan sens saat tegang merusak konsistensi memori otot. Reset tempo & protokol tim mengembalikan kualitas keputusan.",
            "Mengubah sens atau membalas tilt dengan agresi berlebihan mempercepat comeback lawan.",
            "Gerak Saat Nembak"),

        new QuizScenario(
            "MR-02", GamesenseCategory.MentalReset,
            "Ranked · Mid-Match", "0-2 duel · Merasa aim meleset",
            "Dalam dua ronde terakhir kamu kalah duel karena menembak terlalu cepat saat A/D belum benar-benar berhenti.",
            new[]
            {
                "Langsung spray crouch setiap kali melihat musuh dari jarak jauh.",
                "Sederhanakan duel: ambil off-angle atau tunggu crosshair stabil & berhenti bersih sebelum 1-2 peluru.",
                "Berhenti strafe sepenuhnya dan berdiri diam dari awal ronde.",
                "Ubah crosshair dan resolusi layar di tengah match."
            },
            1,
            "Saat ritme movement mulai goyang, fokus ke dua hal paling dasar: berhenti bersih sebelum klik dan disiplin burst 1–2 peluru.",
            "Panik menembak lebih cepat saat masih bergerak justru membuat bullet spread melebar dan mengunci kekalahan duel.",
            "Gerak Saat Nembak")
    };

    public static string CategoryLabel(GamesenseCategory category) => category switch
    {
        GamesenseCategory.ManAdvantage => "Man-Advantage",
        GamesenseCategory.PostPlant => "Post-Plant",
        GamesenseCategory.Economy => "Ekonomi",
        GamesenseCategory.TimingInfo => "Info & Timing",
        GamesenseCategory.UtilityTrade => "Trade & Utility",
        _ => "Mental & Disiplin"
    };

    public static string CategoryCode(GamesenseCategory category) => category.ToString();

    public static string FormatCategoryFromCode(string code) => code switch
    {
        "All" => "Semua",
        "ManAdvantage" => "Man-Advantage",
        "PostPlant" => "Post-Plant",
        "Economy" => "Ekonomi",
        "TimingInfo" => "Info & Timing",
        "UtilityTrade" => "Trade & Utility",
        "MentalReset" => "Mental & Disiplin",
        _ => code
    };

    public static List<PreparedQuizQuestion> PickSession(GamesenseCategory? filter, int count, Random rng)
    {
        IEnumerable<QuizScenario> pool = filter.HasValue
            ? Scenarios.Where(s => s.Category == filter.Value)
            : Scenarios;

        var list = pool.ToList();
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        if (count > 0 && count < list.Count)
            list = list.Take(count).ToList();

        var prepared = new List<PreparedQuizQuestion>(list.Count);
        foreach (var s in list)
        {
            var indices = Enumerable.Range(0, s.Options.Length).ToArray();
            for (int i = indices.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (indices[i], indices[j]) = (indices[j], indices[i]);
            }

            var shuffledOpts = new string[indices.Length];
            int newCorrect = 0;
            for (int i = 0; i < indices.Length; i++)
            {
                shuffledOpts[i] = s.Options[indices[i]];
                if (indices[i] == s.CorrectIndex)
                    newCorrect = i;
            }
            prepared.Add(new PreparedQuizQuestion(s, shuffledOpts, newCorrect));
        }

        return prepared;
    }

    public static int CountPassedChecks(int checksMask)
    {
        int passed = 0;
        for (int i = 0; i < ReplayChecklist.Length; i++)
        {
            if ((checksMask & (1 << i)) != 0)
                passed++;
        }
        return passed;
    }
}
