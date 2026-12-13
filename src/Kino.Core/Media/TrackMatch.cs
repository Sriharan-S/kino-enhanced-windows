using System.Text.RegularExpressions;
using Kino.Core.Protocol;

namespace Kino.Core.Media;

/// <summary>Which part of an item's tracks for everyone: the audio track or the subtitles.</summary>
public enum TrackKind { Audio, Subtitle }

/// <summary>
/// Tracks for everyone (feature <c>tracks.control</c>, docs §13.8, Reference-Subtitles-View-and-Storage §3.4): describing
/// this device's tracks, matching a described track against them, the allowed set of a lock, and the labels. Pure rules,
/// shared by the panels and <see cref="TrackPolicy"/>; the same vectors as every client (<c>protocol/track-vectors</c>).
/// </summary>
public static partial class TrackMatch
{
    /// <summary>ISO 639-2 (B and T) codes that have an ISO 639-1 code, the standard table.</summary>
    private static readonly Dictionary<string, string> Iso6392To1 = BuildIsoTable();

    /// <summary>
    /// A language tag compared by its primary subtag in lower case, ISO 639-2 turned into 639-1 where one exists
    /// (<c>eng</c> → <c>en</c>, <c>ger</c>/<c>deu</c> → <c>de</c>); <c>und</c>, <c>mul</c>, <c>zxx</c> and nothing are
    /// "no language" (null).
    /// </summary>
    public static string? Norm(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        string primary = tag.Trim().Split('-', '_')[0].ToLowerInvariant();
        if (primary.Length == 0 || primary is "und" or "mul" or "zxx") return null;
        return Iso6392To1.TryGetValue(primary, out var two) ? two : primary;
    }

    /// <summary>The full tag after <see cref="Norm"/> of its primary subtag, lower case ("pt-BR" → "pt-br", "por-BR" → "pt-br").</summary>
    public static string? FullTag(string? tag)
    {
        if (Norm(tag) is not { } primary) return null;
        var parts = tag!.Trim().Replace('_', '-').Split('-');
        return string.Join("-", new[] { primary }.Concat(parts.Skip(1).Select(p => p.ToLowerInvariant())));
    }

    /// <summary>Titles compared case-insensitively, runs of whitespace as one, trimmed.</summary>
    public static bool TitleEquals(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(Spaces().Replace(a.Trim(), " "), Spaces().Replace(b.Trim(), " "), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The index (1-based, as in <paramref name="tracks"/>) of this device's track that best matches <paramref name="r"/>,
    /// or null: candidates by language (or, without one with that language, no-language tracks with an equal title), else
    /// by title, else by index; the best score wins, ties to the lowest index.
    /// </summary>
    public static int? Match(TrackRef r, IReadOnlyList<TrackRef> tracks)
    {
        IEnumerable<TrackRef> candidates;
        if (Norm(r.Lang) is { } lang)
        {
            var sameLang = tracks.Where(t => Norm(t.Lang) == lang).ToList();
            candidates = sameLang.Count > 0 ? sameLang : tracks.Where(t => Norm(t.Lang) is null && TitleEquals(t.Title, r.Title));
        }
        else if (!string.IsNullOrWhiteSpace(r.Title)) candidates = tracks.Where(t => TitleEquals(t.Title, r.Title));
        else candidates = tracks.Where(t => t.Index == r.Index);

        TrackRef? best = null;
        int bestScore = int.MinValue;
        foreach (var t in candidates.OrderBy(t => t.Index))
        {
            int s = Score(r, t);
            if (s > bestScore) { best = t; bestScore = s; }
        }
        return best?.Index;
    }

    /// <summary>title equal +4, codec +2, channels +2, forced +1, full language tag +1, index +1 (each only when both have it).</summary>
    public static int Score(TrackRef r, TrackRef t)
    {
        int s = 0;
        if (TitleEquals(r.Title, t.Title)) s += 4;
        if (!string.IsNullOrEmpty(r.Codec) && !string.IsNullOrEmpty(t.Codec) && string.Equals(r.Codec, t.Codec, StringComparison.OrdinalIgnoreCase)) s += 2;
        if (r.Channels is int rc && t.Channels is int tc && rc == tc) s += 2;
        if (r.Forced is bool rf && t.Forced is bool tf && rf == tf) s += 1;
        if (FullTag(r.Lang) is { } rl && FullTag(t.Lang) is { } tl && rl == tl) s += 1;
        if (r.Index == t.Index) s += 1;
        return s;
    }

    /// <summary>A described choice on this device: Off for Off, else the matched track's index, else null (no match).</summary>
    public static TrackPick? Match(TrackOption option, IReadOnlyList<TrackRef> tracks) =>
        option.IsOff ? TrackPick.Off : Match(option.Track!, tracks) is int i ? TrackPick.Track(i) : null;

    /// <summary>
    /// The lock's allowed set on this device: every allowed entry's match, plus Off if allowed. Null when there is no lock,
    /// or when nothing matches and Off isn't allowed (the lock doesn't apply on this device).
    /// </summary>
    public static AllowedSet? Allowed(TrackPart? part, IReadOnlyList<TrackRef> tracks)
    {
        if (part?.Allowed is not { } allowed) return null;
        var indexes = new SortedSet<int>();
        bool off = false;
        foreach (var e in allowed)
        {
            if (e.IsOff) off = true;
            else if (Match(e.Track!, tracks) is int i) indexes.Add(i);
        }
        return indexes.Count == 0 && !off ? null : new AllowedSet(indexes, off);
    }

    /// <summary>The first allowed entry (in the setter's order) that this device has: the lock-only choice.</summary>
    public static TrackPick? FirstAllowed(TrackPart part, IReadOnlyList<TrackRef> tracks)
    {
        foreach (var e in part.Allowed ?? [])
            if (Match(e, tracks) is { } pick) return pick;
        return null;
    }

    /// <summary>"title · LANG · codec · {n} ch" (empty parts left out), "· Forced" for forced subtitles, or "Track {index}".</summary>
    public static string Label(TrackRef t)
    {
        var parts = new List<string?> { t.Title?.Trim(), t.Lang?.Trim().ToUpperInvariant(), t.Codec?.Trim(), t.Channels is int ch ? $"{ch} ch" : null };
        if (t.Forced == true) parts.Add("Forced");
        string label = string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
        return label.Length > 0 ? label : $"Track {t.Index}";
    }

    public static string Label(TrackOption o) => o.IsOff ? "Off" : Label(o.Track!);

    /// <summary>
    /// A track of this device as it is sent (protocol §9.2): its index among the tracks of its kind that come with the
    /// video, language (not empty or <c>und</c>), title (at most 100 characters), codec (at most 32 of A-Z a-z 0-9 . _ + -),
    /// channels for audio, forced for subtitles. <paramref name="codecAndChannels"/> false for YouTube's tracks (described
    /// by YouTube's language code and name only).
    /// </summary>
    public static TrackRef Describe(int index, TrackKind kind, string? lang, string? title, string? codec, int? channels, bool? forced, bool codecAndChannels = true)
    {
        string? l = string.IsNullOrWhiteSpace(lang) || lang.Trim().Equals("und", StringComparison.OrdinalIgnoreCase) ? null : lang.Trim();
        if (l is not null && (l.Length > 16 || !LangTag().IsMatch(l))) l = null;
        string? ti = string.IsNullOrWhiteSpace(title) ? null : CleanTitle(title);
        string? c = codecAndChannels && !string.IsNullOrWhiteSpace(codec) && CodecName().IsMatch(codec.Trim()) ? codec.Trim() : null;
        int? ch = codecAndChannels && kind == TrackKind.Audio && channels is int n and >= 1 and <= 64 ? n : null;
        bool? f = kind == TrackKind.Subtitle ? forced : null;
        return new TrackRef(Math.Clamp(index, 1, 999), l, ti, c, ch, f);
    }

    /// <summary>A title as the theatre keeps it: control characters out, whitespace runs as one, at most 100 characters.</summary>
    public static string? CleanTitle(string title)
    {
        string t = Spaces().Replace(new string([.. title.Where(ch => !char.IsControl(ch))]), " ").Trim();
        if (t.Length > 100) t = t[..100].TrimEnd();
        return t.Length == 0 ? null : t;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^[A-Za-z]{1,8}(-[A-Za-z0-9]{1,8})*$")]
    private static partial Regex LangTag();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.+-]{0,31}$")]
    private static partial Regex CodecName();

    private static Dictionary<string, string> BuildIsoTable()
    {
        // ISO 639-2/B and /T → ISO 639-1 (every 639-1 language; where B and T differ, both).
        const string table =
            "aar aa,abk ab,afr af,aka ak,alb sq,sqi sq,amh am,ara ar,arg an,arm hy,hye hy,asm as,ava av,ave ae,aym ay,aze az," +
            "bak ba,bam bm,baq eu,eus eu,bel be,ben bn,bis bi,bos bs,bre br,bul bg,bur my,mya my,cat ca,cha ch,che ce,chi zh," +
            "zho zh,chu cu,chv cv,cor kw,cos co,cre cr,cze cs,ces cs,dan da,div dv,dut nl,nld nl,dzo dz,eng en,epo eo,est et," +
            "ewe ee,fao fo,fij fj,fin fi,fre fr,fra fr,fry fy,ful ff,geo ka,kat ka,ger de,deu de,gla gd,gle ga,glg gl,glv gv," +
            "gre el,ell el,grn gn,guj gu,hat ht,hau ha,heb he,her hz,hin hi,hmo ho,hrv hr,hun hu,ibo ig,ice is,isl is,ido io," +
            "iii ii,iku iu,ile ie,ina ia,ind id,ipk ik,ita it,jav jv,jpn ja,kal kl,kan kn,kas ks,kau kr,kaz kk,khm km,kik ki," +
            "kin rw,kir ky,kom kv,kon kg,kor ko,kua kj,kur ku,lao lo,lat la,lav lv,lim li,lin ln,lit lt,ltz lb,lub lu,lug lg," +
            "mac mk,mkd mk,mah mh,mal ml,mao mi,mri mi,mar mr,may ms,msa ms,mlg mg,mlt mt,mon mn,nau na,nav nv,nbl nr,nde nd," +
            "ndo ng,nep ne,nno nn,nob nb,nor no,nya ny,oci oc,oji oj,ori or,orm om,oss os,pan pa,per fa,fas fa,pli pi,pol pl," +
            "por pt,pus ps,que qu,roh rm,rum ro,ron ro,run rn,rus ru,sag sg,san sa,sin si,slo sk,slk sk,slv sl,sme se,smo sm," +
            "sna sn,snd sd,som so,sot st,spa es,srd sc,srp sr,ssw ss,sun su,swa sw,swe sv,tah ty,tam ta,tat tt,tel te,tgk tg," +
            "tgl tl,tha th,tib bo,bod bo,tir ti,ton to,tsn tn,tso ts,tuk tk,tur tr,twi tw,uig ug,ukr uk,urd ur,uzb uz,ven ve," +
            "vie vi,vol vo,wel cy,cym cy,wln wa,wol wo,xho xh,yid yi,yor yo,zha za,zul zu";
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in table.Split(','))
        {
            var kv = pair.Split(' ');
            d[kv[0]] = kv[1];
        }
        return d;
    }
}

/// <summary>What plays, or is to be played, of one kind: Off (subtitles), a track by its index, or something that doesn't
/// come with the video (a subtitle file of the viewer's own, or a shared one).</summary>
public sealed record TrackPick(int Index, bool IsOff, bool IsOther)
{
    public static readonly TrackPick Off = new(0, true, false);
    public static readonly TrackPick Other = new(0, false, true);
    public static TrackPick Track(int index) => new(index, false, false);
    public override string ToString() => IsOff ? "off" : IsOther ? "other" : $"track {Index}";
}

/// <summary>A lock's allowed set on this device: track indexes and whether Off is allowed.</summary>
public sealed record AllowedSet(IReadOnlySet<int> Indexes, bool Off)
{
    public bool Allows(TrackPick pick) => pick.IsOff ? Off : !pick.IsOther && Indexes.Contains(pick.Index);
}
