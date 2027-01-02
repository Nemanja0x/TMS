using System.Security.Cryptography;
using System.Text;

namespace Tms.Domain;

// ---------- Druga potvrda ----------
/// <summary>Druga potvrda jednog korisnika. Tajna je zaštićena ključem servisa i posle podešavanja se više nikome ne prikazuje.</summary>
public class UserFactor : Entity
{
    public int UserId { get; set; }
    [Secret] public string? Secret { get; set; }
    /// <summary>Nova tajna koja čeka prvi ispravan kod; dotle važi stara.</summary>
    [Secret] public string? Pending { get; set; }
    [SystemMaintained] public DateTime? PendingUtc { get; set; }
    public DateTime? ActivatedUtc { get; set; }
    /// <summary>Oznaka ovog podešavanja; prijava važi samo dok nosi istu, pa poništavanje odmah gasi i stare prijave.</summary>
    [Secret] public string Stamp { get; set; } = "";
    /// <summary>Poslednji iskorišćeni korak vremena: isti ili stariji kod se ne prima drugi put.</summary>
    [SystemMaintained] public long LastStep { get; set; }
    [SystemMaintained] public int Failures { get; set; }
    [SystemMaintained] public DateTime? LockedUntilUtc { get; set; }
    [Secret] public string CodeSalt { get; set; } = "";
    /// <summary>Heševi neiskorišćenih rezervnih kodova.</summary>
    [Secret] public List<string> Codes { get; set; } = new();
}

/// <summary>Jednokratni kod po vremenu (RFC 6238: HMAC-SHA1, korak 30 sekundi) i zapis tajne u osnovi 32 (RFC 4648).</summary>
public static class Totp
{
    public const int StepSeconds = 30, Digits = 6, SecretBytes = 20;
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static long Step(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds() / StepSeconds;
    public static string Code(byte[] secret, long step, int digits = Digits)
    {
        var counter = new byte[8]; for (var i = 7; i >= 0; i--) { counter[i] = (byte)step; step >>= 8; }
        var hash = HMACSHA1.HashData(secret, counter); var at = hash[^1] & 0x0f;
        var number = (hash[at] & 0x7f) << 24 | hash[at + 1] << 16 | hash[at + 2] << 8 | hash[at + 3];
        var limit = 1; for (var i = 0; i < digits; i++) limit *= 10;
        return (number % limit).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }
    /// <summary>
    /// Korak kome kod pripada, ili null. Prima se i jedan korak ranije i kasnije, zbog razlike u satovima.
    /// Korak koji nije noviji od <paramref name="lastStep"/> je već iskorišćen i odbija se.
    /// </summary>
    public static long? Match(byte[] secret, string code, DateTime utc, long lastStep)
    {
        if (code.Length != Digits || !code.All(char.IsAsciiDigit)) return null;
        var now = Step(utc); long? found = null; var given = Encoding.ASCII.GetBytes(code);
        for (var step = now - 1; step <= now + 1; step++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), given) && step > lastStep) found ??= step;
        return found;
    }
    public static string ToBase32(byte[] data)
    {
        var text = new StringBuilder(); int buffer = 0, bits = 0;
        foreach (var b in data) { buffer = buffer << 8 | b; bits += 8; while (bits >= 5) { text.Append(Alphabet[buffer >> (bits - 5) & 31]); bits -= 5; } buffer &= (1 << bits) - 1; }
        if (bits > 0) text.Append(Alphabet[buffer << (5 - bits) & 31]);
        return text.ToString();
    }
    public static byte[] FromBase32(string text)
    {
        var data = new List<byte>(); int buffer = 0, bits = 0;
        foreach (var c in text.ToUpperInvariant())
        {
            if (c is ' ' or '-' or '=') continue; var value = Alphabet.IndexOf(c); if (value < 0) throw new Rules.DomainException("Tajna nije u ispravnom obliku.");
            buffer = buffer << 5 | value; bits += 5; if (bits >= 8) { data.Add((byte)(buffer >> (bits - 8))); bits -= 8; } buffer &= (1 << bits) - 1;
        }
        return data.ToArray();
    }
}

// ---------- Prijava nalogom firme ----------
/// <summary>
/// Nalog firme koji se javio pri prijavi. Prepoznaje se po izdavaču i stalnoj oznaci, a ne po mejlu: mejl može da se promeni ili dodeli drugom.
/// Dok ga administrator ne poveže sa korisnikom, ne otvara ništa.
/// </summary>
public class CompanyIdentity : Entity
{
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public int? UserId { get; set; }
    public string? Email { get; set; }
    public string? Name { get; set; }
    /// <summary>Grupe iz poslednje prijave, da administrator vidi šta da upiše u pravila.</summary>
    [SystemMaintained] public List<string> Groups { get; set; } = new();
    public DateTime FirstSeenUtc { get; set; }
    [SystemMaintained] public DateTime LastSeenUtc { get; set; }
    public DateTime? LinkedUtc { get; set; }
    public string? LinkedBy { get; set; }
}
/// <summary>Koja uloga pripada grupi iz naloga firme. Važi prva grupa sa spiska u kojoj je korisnik.</summary>
public class GroupRole { public string Group { get; set; } = ""; public int RoleId { get; set; } public string? Note { get; set; } }

/// <summary>Bezbednosna podešavanja koja menja administrator. Podrazumevano ne menjaju ništa u dotadašnjem radu.</summary>
public class SecuritySettings : Entity
{
    /// <summary>Uloge kojima je druga potvrda obavezna.</summary>
    public List<int> SecondFactorRoles { get; set; } = new();
    /// <summary>Druga potvrda je obavezna i za korisnike portala.</summary>
    public bool SecondFactorPortal { get; set; }
    /// <summary>Vrste izmena koje čekaju odobrenje drugog lica.</summary>
    public List<string> Approvals { get; set; } = new();
    public int ApprovalHours { get; set; } = 72;
    public int InactiveDays { get; set; } = 90;
    public int KeyMaxAgeDays { get; set; } = 365;
    /// <summary>Uloge iz grupa naloga firme. Prazan spisak: uloga ostaje ona koju je dao administrator.</summary>
    public List<GroupRole> Groups { get; set; } = new();
    /// <summary>Lozinkom i karticom se prijavljuju samo izabrani zaposleni, za hitan slučaj; ostali nalogom firme.</summary>
    public bool LocalRestricted { get; set; }
    public List<int> LocalUsers { get; set; } = new();
}

// ---------- Odobrenje drugog lica ----------
public enum ApprovalStatus { Waiting, Approved, Refused, Withdrawn, Expired }
/// <summary>Izmena koja čeka da je odobri drugi čovek. Sadržaj je zaštićen, jer može da nosi i novu lozinku; briše se čim se odluči.</summary>
public class ApprovalRequest : Entity
{
    public string Action { get; set; } = "";
    public string Kind { get; set; } = "";
    public int? TargetId { get; set; }
    public string Title { get; set; } = "";
    public List<AuditChange> Changes { get; set; } = new();
    [Secret] public string? Payload { get; set; }
    /// <summary>Pravo koje izmena traži; isto pravo mora da ima i onaj ko je odobrava.</summary>
    public string Permission { get; set; } = "";
    public int ProposedById { get; set; }
    public string? ProposedBy { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public ApprovalStatus Status { get; set; }
    public int? DecidedById { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public string? Reason { get; set; }
}

// ---------- Pregled bezbednosti ----------
/// <summary>Ključ uređaja iz podešavanja: od kada ga servis poznaje. Sam ključ se ne čuva, samo heš.</summary>
public class DeviceKeySeen : Entity
{
    public string Name { get; set; } = "";
    [Secret] public string Hash { get; set; } = "";
    public DateTime FirstSeenUtc { get; set; }
}

/// <summary>Pečat jednog zapisa iz istorije izmena. Svaki sadrži i prethodni, pa se naknadna izmena, brisanje ili umetanje vidi.</summary>
public class AuditSeal : Entity
{
    public int EntryId { get; set; }
    public string Hash { get; set; } = "";
    public DateTime SealedUtc { get; set; }
}
