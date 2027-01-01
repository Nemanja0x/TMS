using System.Text;
using System.Text.RegularExpressions;
using Tms.Application.Localization;
using Xunit;

namespace Tms.Tests;

public class MessageCatalogTests
{
    private static string En(string text) => MessageCatalog.Translate(text, "en");

    private static (string Sr, string En)[] Entries => ((string, string)[])typeof(MessageCatalog).Assembly
        .GetType("Tms.Application.Localization.MessagesEn", true)!.GetField("Entries")!.GetValue(null)!;

    [Theory]
    // bez umetaka
    [InlineData("Nalog je poništen.", "The shipment is cancelled.")]
    [InlineData("Broj otpremnice", "Delivery note number")]
    [InlineData("   razlika u odnosu na deklarisano", "   difference from declared")]
    // sa umecima
    [InlineData("Kreiran nalog U-000012.", "Shipment U-000012 created.")]
    [InlineData("Vozilo NI 123-AA / NI 9-X (red. br. 4) pozvano na ostrvo A1L.", "Vehicle NI 123-AA / NI 9-X (No. 4) called to bay A1L.")]
    // drugačiji redosled umetaka
    [InlineData("Transakciji U-000001-1-ab12cd ručno dodeljen sublot T1-001.", "Batch T1-001 manually assigned to transaction U-000001-1-ab12cd.")]
    [InlineData("Server je na čitanje 5 čvorova vratio 4 vrednosti.", "The server returned 4 values when reading 5 nodes.")]
    // umetak koji je i sam poznat tekst
    [InlineData("Nalog #7 ne postoji.", "Shipment #7 does not exist.")]
    [InlineData("Polje 'Naziv' je obavezno.", "Field 'Name' is required.")]
    [InlineData("Dodato: Utakačka ruka 'FKIC A1L-1'.", "Added: Loading arm 'FKIC A1L-1'.")]
    [InlineData("Rezervoar se koristi u drugim zapisima i ne može se obrisati.", "Tank is used in other records and cannot be deleted.")]
    [InlineData("Ostrvo A2: Čeka slobodno ostrvo.", "Bay A2: Waiting for a free bay.")]
    [InlineData("Ulazna rampa otvorena za vozilo NI 123-AA (kartica).", "Entry barrier opened for vehicle NI 123-AA (card).")]
    [InlineData("Nemate pravo za ovu radnju: Izmena porudžbina.", "You do not have permission for this action: Edit orders.")]
    [InlineData("Stavka 3 uklonjena iz reda: nalog poništen iz ERP-a.", "Entry 3 removed from the queue: shipment cancelled from the ERP.")]
    // umetak koji je cela poruka ili spisak poruka
    [InlineData("Čitač ostrvo A1L, kartica TAG-1: Nalog U-000001 još nije utovaren.", "Reader at bay A1L, card TAG-1: Shipment U-000001 is not loaded yet.")]
    [InlineData("Merenje rezervoara T1 nije dostupno. Nema veze sa sistemom automatike. Povezivanje sa sistemom automatike nije uspelo: server nije odgovorio na vreme.",
        "Measurement of tank T1 is not available. There is no connection to the automation system. Connecting to the automation system failed: the server did not respond in time.")]
    [InlineData("Lozinka ne ispunjava pravila: mora imati najmanje 12 znakova; mora sadržati cifru.", "The password does not meet the rules: must have at least 12 characters; must contain a digit.")]
    [InlineData("najmanje 12 znakova, veliko slovo, cifra, bez korisničkog imena, imena i prezimena, ne sme biti česta lozinka, ne sme biti nijedna od prethodnih 5",
        "at least 12 characters, an uppercase letter, a digit, without the username, first name or last name, must not be a common password, must not be any of the previous 5")]
    [InlineData("Pozicija nije ispravna. Koloseci: 1 (mesta 1-6), 2 (mesta 1-5).", "The position is not valid. Tracks: 1 (places 1-6), 2 (places 1-5).")]
    [InlineData("Kreiran sublot T1-002: 500 L15 (Prijem VP-000003, vagon 33 72 7840 001-1).", "Batch T1-002 created: 500 L15 (Receipt VP-000003, wagon 33 72 7840 001-1).")]
    public void Prevodi_poruku(string sr, string en) => Assert.Equal(en, En(sr));

    [Theory]
    // varijante koje u kodu bira uslov unutar poruke
    [InlineData("Vozilo NI 1 je blokirano.", "Vehicle NI 1 is blocked.")]
    [InlineData("Vozilo NI 1 je blokirano (kvar).", "Vehicle NI 1 is blocked (kvar).")]
    [InlineData("Vozilo NI 1 blokirano: kvar.", "Vehicle NI 1 blocked: kvar.")]
    [InlineData("Vozilo NI 1 odblokirano.", "Vehicle NI 1 unblocked.")]
    [InlineData("Kreirana prodajna porudžbina #4.", "Sales order #4 created.")]
    [InlineData("Kreirana porudžbenica #4.", "Purchase order #4 created.")]
    [InlineData("Izmenjena podešavanja reda čekanja (automatika: isključena, signal: ShipmentLoaded).", "Queue settings changed (automatic mode: off, signal: ShipmentLoaded).")]
    [InlineData("Nalog U-1 ušao u red čekanja, redni broj 2 (prioritetno).", "Shipment U-1 entered the queue, number 2 (priority).")]
    [InlineData("Nalog U-1: komora 2, utočeno 100,5 L15.", "Shipment U-1: compartment 2, 100,5 L15 loaded.")]
    [InlineData("Nalog U-1: komora 2, utočeno 100 L15 (merenje NEVALIDNO) - prekinuto.", "Shipment U-1: compartment 2, 100 L15 loaded (measurement INVALID) - interrupted.")]
    [InlineData("Nalog P-1: prijem proknjižen (po reklamaciji).", "Shipment P-1: receipt booked (by claim).")]
    [InlineData("Nalog PV-1: povraćaj zaključen (bez promene stanja). ERP interfejs se ne aktivira.", "Shipment PV-1: return closed (no stock change). The ERP interface is not triggered.")]
    [InlineData("Vozilo NI 1 napustilo pretakalište bez završenog utovara.", "Vehicle NI 1 left the loading station without completing loading.")]
    [InlineData("Početno vaganje vagona 33-1 mora biti pre istovara.", "The initial weighing of wagon 33-1 must take place before unloading.")]
    [InlineData("Završno vaganje vagona 33-1 je moguće tek posle utovara.", "The final weighing of wagon 33-1 is only possible after loading.")]
    [InlineData("Nalog VP-1: vagon 33-1, tara 23500 kg (ručni unos).", "Shipment VP-1: wagon 33-1, tare 23500 kg (manual entry).")]
    [InlineData("Nalog VP-1: vagon 33-1, bruto 73500 kg.", "Shipment VP-1: wagon 33-1, gross 73500 kg.")]
    [InlineData("Nalog VP-1: segment 4, merilo 9000 L15 (kontrolno) - prekinuto.", "Shipment VP-1: segment 4, meter 9000 L15 (control) - interrupted.")]
    [InlineData("Nalog VP-1: vagon 33-1 - reklamacija prema isporučiocu.", "Shipment VP-1: wagon 33-1 - claim against the supplier.")]
    [InlineData("Sublot T1-001 postavljen kao neaktivan.", "Batch T1-001 set to inactive.")]
    [InlineData("Transfer T-1 zaključen: 50 L15 (po merenju odredišnog rezervoara).", "Transfer T-1 closed: 50 L15 (measured in the destination tank).")]
    [InlineData("ERP: slanje 'GoodsIssue' nije uspelo (2. pokušaj): ERP nije dostupan (simulacija prekida veze).", "ERP: sending 'GoodsIssue' failed (attempt 2): The ERP is not available (simulated connection loss).")]
    [InlineData("Lozinka ističe za 1 dan.", "Your password expires in 1 day.")]
    [InlineData("Lozinka ističe za 5 dana.", "Your password expires in 5 days.")]
    [InlineData("Interni broj povraćaja je obavezan.", "The internal return number is required.")]
    [InlineData("Vaga nije dostupna (BadNotConnected). Masa se može uneti ručno.", "The scale is not available (BadNotConnected). The mass can be entered manually.")]
    [InlineData("Uzorak Q-000002: roba u rezervoaru T2 je odbijena.", "Sample Q-000002: goods in tank T2 rejected.")]
    [InlineData("Sumpor: 12.1 je iznad najviše dozvoljenog 10.", "Sumpor: 12.1 is above the maximum of 10.")]
    [InlineData("Rezervoar T1: uzorak Q-000001 čeka odluku laboratorije.", "Tank T1: sample Q-000001 is waiting for the laboratory's decision.")]
    [InlineData("Isporuka je zaustavljena za kupca Jug: dug", "Deliveries are on hold for customer Jug: dug")]
    [InlineData("Termin je popunjen; izaberite drugi.", "The slot is full; choose another.")]
    [InlineData("Vaš termin počinje 31.12. u 14:30; prijava je moguća 30 min ranije.", "Your appointment starts on 31.12. at 14:30; check-in opens 30 min earlier.")]
    // dokumenti
    [InlineData("Otpremnica U-000001/2", "Delivery note U-000001/2")]
    [InlineData("Zapisnik o prijemu naftnih derivata iz VC VP-000001", "Rail tank wagon product receipt record VP-000001")]
    [InlineData("835 (laboratorija)", "835 (laboratory)")]
    [InlineData("-120 L15 / -100 kg / -1,20 % - PREKO DOZVOLJENOG", "-120 L15 / -100 kg / -1,20 % - ABOVE THE ALLOWED LIMIT")]
    [InlineData("otuđenje: plomba skinuta", "theft: plomba skinuta")]
    public void Prevodi_varijante(string sr, string en) => Assert.Equal(en, En(sr));

    [Theory]
    [InlineData("Potpuno nepoznata poruka 12.")]
    [InlineData("Prijem robe je danas zatvoren")]
    [InlineData("Primer a.d.")]
    [InlineData("   ")]
    [InlineData("")]
    public void Nepoznat_tekst_ostaje_isti(string text) => Assert.Equal(text, En(text));

    [Theory]
    [InlineData("en", true)]
    [InlineData("EN", true)]
    [InlineData("en-GB", true)]
    [InlineData("en-GB,en;q=0.9", true)]
    [InlineData("de-DE,de;q=0.9,en;q=0.5", true)]
    [InlineData("sr;q=0.4,en;q=0.8", true)]
    [InlineData("sr", false)]
    [InlineData("sr-Latn-RS,sr;q=0.9,en;q=0.8", false)]
    [InlineData("en;q=0", false)]
    [InlineData("de", false)]
    [InlineData(";;,q=,", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Jezik_se_bira_iz_oznake_ili_zaglavlja(string? language, bool english) =>
        Assert.Equal(english ? "The shipment is cancelled." : "Nalog je poništen.", MessageCatalog.Translate("Nalog je poništen.", language));

    [Fact]
    public void Istovremeni_pozivi_i_dugacak_tekst_ne_prave_gresku()
    {
        Parallel.For(0, 20_000, i => Assert.Equal($"Shipment U-{i} created.", En($"Kreiran nalog U-{i}.")));
        var text = "Nalog " + string.Concat(Enumerable.Repeat(": komora , utočeno  L15", 5_000));
        Assert.NotNull(En(text));
    }

    [Fact]
    public void Katalog_je_ispravan()
    {
        var problems = Entries.GroupBy(e => e.Sr).Where(g => g.Count() > 1).Select(g => $"dvaput: {g.Key}").ToList();
        static string Holes(string s) => string.Join(",", Regex.Matches(s, @"\{(\d+)[^}]*\}").Select(m => m.Groups[1].Value).Order());
        problems.AddRange(Entries.Where(e => Holes(e.Sr) != Holes(e.En)).Select(e => $"umeci se ne slažu: {e.Sr}"));
        // Svaki obrazac mora da prepozna baš svoj tekst: određeniji obrazac ne sme da ga preuzme.
        foreach (var (sr, en) in Entries)
        {
            static string Fill(string s) => Regex.Replace(s, @"\{(\d+)[^}]*\}", m => $"X{m.Groups[1].Value}");
            if (En(Fill(sr)) != Fill(en)) problems.Add($"{Fill(sr)} => {En(Fill(sr))}");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Svaka srpska poruka iz izvornog koda mora imati prevod. Poruke sa uslovom unutar umetka i poruke sastavljene sabiranjem se preskaču;
    /// one su pokrivene primerima iznad.
    /// </summary>
    [Fact]
    public void Sve_poruke_iz_koda_imaju_prevod()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !System.IO.Directory.Exists(Path.Combine(root.FullName, "src", "Tms.Domain"))) root = root.Parent;
        Assert.True(root is not null, "Koren repozitorijuma nije pronađen.");
        var missing = new List<string>(); var seen = 0;
        foreach (var project in new[] { "Tms.Domain", "Tms.Application" })
            foreach (var file in System.IO.Directory.EnumerateFiles(Path.Combine(root.FullName, "src", project), "*.cs", SearchOption.AllDirectories))
            {
                var parts = Path.GetRelativePath(root.FullName, file).Split(Path.DirectorySeparatorChar);
                if (parts.Contains("obj") || parts.Contains("bin") || parts.Contains("Localization")) continue;
                var code = File.ReadAllText(file);
                if (code.Split('\n')[0].Contains("// i18n: en")) continue;
                foreach (Match call in Calls.Matches(code))
                {
                    if (ReadLiteral(code, call.Index + call.Length) is not { } text || !IsMessage(text)) continue;
                    seen++; var en = En(text);
                    if (en == text || en.Any("čćžšđČĆŽŠĐ".Contains)) missing.Add($"{Path.GetFileName(file)}: {text} => {en}");
                }
            }
        Assert.True(seen > 0, "Nijedna poruka nije pronađena; provera ne čita izvorni kod.");
        Assert.True(missing.Count == 0, "Bez prevoda na engleski:" + Environment.NewLine + string.Join(Environment.NewLine, missing.Distinct()));
    }

    private static readonly Regex Calls = new(@"\b(?:TmsException(?:\.Conflict)?|DomainException|errors\.Add)\(\s*|\.Write\(\s*LogCategory\.\w+\s*,\s*");

    /// <summary>Poruka je tekst sa bar dve reči; oznake kao "OVERRIDE_REQUIRED" nisu poruke.</summary>
    private static bool IsMessage(string text) => Regex.IsMatch(text, @"\p{L}{2,}.*\s.*\p{L}{2,}", RegexOptions.Singleline);

    /// <summary>Čita tekst koji počinje na datom mestu i umetke zamenjuje probnom vrednošću; null ako nije običan tekst.</summary>
    private static string? ReadLiteral(string code, int i)
    {
        var interpolated = i < code.Length && code[i] == '$';
        if (interpolated) i++;
        if (i >= code.Length || code[i] != '"') return null;
        var sb = new StringBuilder();
        for (i++; i < code.Length && code[i] != '"'; i++)
        {
            if (code[i] == '\\') { sb.Append(code[++i]); continue; }
            if (!interpolated || code[i] is not ('{' or '}')) { sb.Append(code[i]); continue; }
            if (code[i + 1] == code[i]) { sb.Append(code[i++]); continue; }
            int start = i + 1, depth = 0; var text = false;
            for (; ; i++)
            {
                if (code[i] == '"') text = !text;
                else if (!text && code[i] == '{') depth++;
                else if (!text && code[i] == '}' && --depth == 0) break;
            }
            var hole = code[start..i];
            if (hole.Contains('"') && hole.Contains(" ? ")) return null;       // uslov bira deo poruke
            sb.Append(hole == "label" ? "Segment 1" : "X7");
        }
        return code[(i + 1)..].TrimStart().StartsWith('+') ? null : sb.ToString();
    }
}
