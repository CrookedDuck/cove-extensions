namespace TagOrganizer;

/// <summary>The groups a new plan starts with, in display order, and their keywords.</summary>
public static class Defaults
{
    public static List<PlanGroup> Groups() =>
    [
        G("acts", "Acts", "#e5484d", "What happens: oral, penetration, manual, kissing.",
            "blowjob", "oral", "anal", "vaginal", "sex", "fucking", "handjob", "fingering", "kissing", "masturbation",
            "rimming", "cunnilingus", "deepthroat", "footjob", "titjob", "titfuck", "squirting", "licking", "sucking",
            "penetration", "double penetration", "fisting", "dildo", "vibrator", "toys", "facesitting", "grinding"),
        G("positions", "Positions", "#f76b15", "Body position: missionary, doggystyle, cowgirl.",
            "missionary", "doggy", "doggystyle", "cowgirl", "reverse cowgirl", "standing", "spooning", "piledriver",
            "sixty nine", "69", "prone bone", "lotus", "scissoring", "position", "side", "kneeling", "lying"),
        G("finish", "Finish", "#ffb224", "How it ends: creampie, facial, cumshot.",
            "creampie", "facial", "cumshot", "cum", "swallow", "swallowing", "orgasm", "finish", "ending", "cum in mouth"),
        G("cast", "Cast", "#a18072", "Who and how many: solo, couple, threesome, girl-girl.",
            "solo", "couple", "threesome", "foursome", "group", "orgy", "gangbang", "lesbian", "girl girl", "boy girl",
            "ffm", "mmf", "bisexual", "interracial", "gay", "swingers"),
        G("location", "Location", "#30a46c", "Where: bedroom, bathroom, office, beach, hotel.",
            "bedroom", "kitchen", "bathroom", "office", "outdoors", "outdoor", "indoors", "beach",
            "pool", "forest", "hotel", "gym", "garden", "public", "balcony",
            "living room", "sauna", "boat", "location", "room", "classroom", "studio", "nature", "park"),
        // StashDB's Surfaces category: what the action takes place on, in or against.
        G("surfaces", "Surfaces", "#86ead4", "What they're on, in or against: bed, couch, desk, shower, car.",
            "against glass", "against wall", "bathtub", "bean bag", "bed", "bench", "billiards table", "pool table",
            "blanket", "car", "carpet", "chair", "armchair", "stool", "cockbox", "couch", "sofa", "countertop", "desk",
            "dresser", "vanity", "examining table", "exercise ball", "floor", "glass chair", "hammock", "helicopter",
            "hot tub", "jacuzzi", "inflatable pool", "inflatable pool toy", "ladder", "latex bed", "limousine",
            "lounger", "lounge chair", "massage table", "mattress", "motorcycle", "ottoman", "piano", "rack", "rocks",
            "sex in the water", "sex swing", "swing", "shower", "stairs", "surface", "surfaces"),
        G("scenario", "Scenario", "#12a594", "The story: massage, casting, roleplay.",
            "massage", "casting", "roleplay", "role play", "teacher", "nurse", "doctor", "student", "boss",
            "secretary", "cheating", "stepmom", "stepsister", "stepdad", "stepbrother", "step", "babysitter", "maid",
            "interview", "story", "party", "audition", "plumber", "pizza", "neighbor", "seduction", "revenge"),
        G("wardrobe", "Wardrobe", "#0090ff", "What they wear in the video: lingerie, stockings, uniform.",
            "lingerie", "stockings", "heels", "high heels", "uniform", "dress", "skirt", "panties", "bra", "bikini",
            "costume", "outfit", "socks", "pantyhose", "boots", "corset", "latex", "leather", "nylon",
            "clothes", "clothing", "clothed", "nude", "naked", "topless", "jeans", "yoga pants", "swimsuit", "fishnet"),
        G("accessories", "Accessories", "#5eb1ef", "What they carry or wear on top: glasses, jewelry, collar, gloves.",
            "accessories", "accessory", "glasses", "sunglasses", "jewelry", "jewellery", "necklace", "earrings", "bracelet",
            "anklet", "ring", "collar", "choker", "gloves", "hat", "cap", "mask", "wig", "watch", "belt", "scarf",
            "headband", "bow", "ribbon", "hair clip", "cat ears", "bunny ears", "tiara", "purse", "bag", "umbrella"),
        G("fetish", "Fetish", "#8e4ec6", "Kinks: feet, BDSM, bondage.",
            "fetish", "bdsm", "bondage", "spanking", "feet", "foot", "femdom", "domination", "submission",
            "choking", "humiliation", "worship", "cuckold", "pegging", "chastity", "tied", "rope", "slave", "kink",
            "golden shower"),
        G("style", "Style", "#d6409f", "Tone: romantic, rough, sensual, amateur.",
            "romantic", "rough", "sensual", "passionate", "amateur", "professional", "hardcore", "softcore",
            "intimate", "artistic", "homemade", "erotic", "glamour", "slow"),
        G("camera", "Camera", "#3e63dd", "How it's shot: POV, close-up, compilation.",
            "pov", "close up", "closeup", "gonzo", "compilation", "behind the scenes", "bts", "webcam", "voyeur",
            "handheld", "slow motion", "selfie", "camera", "cam", "4k", "hd", "vr"),
        G("music", "Music", "#0bd8b6", "The soundtrack: music or none, and its genre (EDM, Hip Hop, Rock).",
            "music", "no music", "soundtrack", "song", "songs", "pmv", "hmv", "music video", "background music",
            "edm", "house", "techno", "trance", "dubstep", "drum and bass", "dnb", "trap", "hip hop", "hiphop", "rap",
            "rock", "metal", "pop", "rnb", "r&b", "jazz", "classical", "phonk", "remix", "beat", "bass", "lofi", "synthwave"),
        G("traits", "Performer traits", "#889096", "Lasting traits that belong on the performer, not the video.",
            "tattoo", "tattoos", "tattooed", "piercing", "piercings", "pierced", "blonde", "brunette", "redhead",
            "natural tits", "fake tits", "big tits", "small tits", "big ass", "curvy", "petite", "skinny", "thick",
            "milf", "mature", "asian", "ebony", "latina", "hairy", "shaved", "busty", "tall", "short hair",
            "long hair", "bbw", "muscular", "freckles", "pale", "tan", "hair", "eyes", "body"),
        G("library", "Library", "#6f6e77", "Housekeeping, not content: needs review, bad quality.",
            "needs review", "review", "bad quality", "low quality", "split", "duplicate", "todo", "to do", "check",
            "broken", "favorite", "delete me", "keep"),
    ];

    private static PlanGroup G(string key, string name, string color, string description, params string[] keywords)
        => new() { Key = key, Name = name, Color = color, Description = description, Keywords = [.. keywords] };

    /// <summary>The group a StashDB category goes to when the user hasn't picked one: the group whose
    /// keywords its name contains, else by StashDB's own group (ACTION, PEOPLE, SCENE).</summary>
    public static string? GroupForCategory(StashCategory category, IReadOnlyList<PlanGroup> groups)
    {
        var words = Text.Words(category.Name);
        var key = Text.Key(category.Name);
        foreach (var (k, hints) in CategoryHints)
            if (groups.Any(g => g.Key == k) && hints.Any(h => words.Contains(h) || key.Contains(h)))
                return k;
        var fallback = (category.Group ?? "").ToUpperInvariant() switch
        {
            "ACTION" => "acts",
            "PEOPLE" => "traits",
            "SCENE" => "scenario",
            _ => null,
        };
        return fallback is not null && groups.Any(g => g.Key == fallback) ? fallback : null;
    }

    // Words in StashDB category names. Checked in this order, so "Position" wins over the ACTION fallback.
    private static readonly (string Group, string[] Hints)[] CategoryHints =
    [
        ("positions", ["position", "positions"]),
        ("finish", ["cum", "finish", "ending", "climax", "orgasm"]),
        ("surfaces", ["surface", "surfaces", "furniture"]),
        ("location", ["location", "locations", "setting", "place", "room"]),
        ("accessories", ["accessories", "accessory", "jewelry", "jewellery"]),
        ("wardrobe", ["clothing", "clothes", "outfit", "wear", "wardrobe", "lingerie", "footwear", "costume"]),
        ("music", ["music", "soundtrack", "audio", "song", "songs", "genre"]),
        ("traits", ["hair", "body", "eye", "eyes", "ethnicity", "tattoo", "piercing", "breast", "breasts", "physical", "age", "skin", "appearance"]),
        ("cast", ["participants", "participant", "cast", "gender", "group", "orientation", "relationship"]),
        ("camera", ["camera", "production", "format", "video", "technical", "filming", "perspective"]),
        ("fetish", ["fetish", "fetishes", "bdsm", "kink", "kinks", "bondage"]),
        ("scenario", ["scenario", "theme", "themes", "roleplay", "role", "plot", "story", "character", "characters"]),
        ("style", ["style", "mood", "tone"]),
        ("acts", ["act", "acts", "action", "sex", "oral", "anal", "penetration", "toys"]),
    ];
}
