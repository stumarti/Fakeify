namespace Fakeify.Core;

/// <summary>Built-in word lists used to generate realistic-looking fake values.</summary>
internal static class Data
{
    public static readonly string[] FirstNames =
    {
        "Ava", "Liam", "Noah", "Emma", "Olivia", "Mia", "Lucas", "Ethan", "Harper", "Amelia",
        "Mason", "Logan", "Ella", "Chloe", "Leo", "Aria", "Zoe", "Nora", "Owen", "Caleb",
        "Ruby", "Ivy", "Jack", "Henry", "Grace", "Isla", "Theo", "Hazel", "Miles", "Clara",
        "Jonah", "Elena", "Felix", "Maya", "Oscar", "Lila", "Ezra", "Iris", "Silas", "Naomi",
        "Arjun", "Priya", "Kenji", "Yuki", "Mateo", "Sofia", "Omar", "Leila", "Tariq", "Anya",
        "Diego", "Lucia", "Kofi", "Amara", "Finn", "Freya", "Hugo", "Elsa", "Ravi", "Mei"
    };

    public static readonly string[] LastNames =
    {
        "Smith", "Johnson", "Brown", "Garcia", "Miller", "Davis", "Lopez", "Wilson", "Anderson", "Thomas",
        "Taylor", "Moore", "Martin", "Lee", "Walker", "Hall", "Young", "King", "Wright", "Scott",
        "Green", "Baker", "Adams", "Nelson", "Hill", "Carter", "Mitchell", "Turner", "Parker", "Collins",
        "Edwards", "Stewart", "Morris", "Reed", "Cook", "Morgan", "Bell", "Murphy", "Bailey", "Rivera",
        "Cooper", "Howard", "Ward", "Cox", "Diaz", "Price", "Bennett", "Wood", "Ross", "Hughes",
        "Patel", "Nguyen", "Kim", "Tanaka", "Silva", "Novak", "Kowalski", "Okafor", "Haddad", "Larsen"
    };

    public static readonly string[] Cities =
    {
        "Springfield", "Riverton", "Fairview", "Lakeside", "Brookfield", "Maplewood", "Oakridge", "Greenville",
        "Clearwater", "Ashford", "Kingsport", "Millbrook", "Westfield", "Northgate", "Pinehurst", "Redwood",
        "Silverton", "Bayview", "Elmstead", "Harborview", "Stonebridge", "Willowdale", "Cedar Falls", "Port Ellis"
    };

    public static readonly string[] States =
    {
        "California", "Texas", "Oregon", "Ohio", "Georgia", "Colorado", "Virginia", "Arizona",
        "Michigan", "Nevada", "Florida", "Washington", "Utah", "Maine", "Iowa", "Vermont"
    };

    public static readonly string[] StateCodes =
    {
        "CA", "TX", "OR", "OH", "GA", "CO", "VA", "AZ", "MI", "NV", "FL", "WA", "UT", "ME", "IA", "VT", "NY", "NC", "MN", "WI"
    };

    public static readonly string[] Countries =
    {
        "Canada", "Germany", "France", "Japan", "Brazil", "Australia", "Spain", "Italy", "Norway", "Sweden",
        "Mexico", "India", "Ireland", "Portugal", "Netherlands", "New Zealand", "Chile", "Kenya", "Poland", "Finland"
    };

    public static readonly string[] CountryCodes2 =
    {
        "CA", "DE", "FR", "JP", "BR", "AU", "ES", "IT", "NO", "SE", "MX", "IN", "IE", "PT", "NL", "NZ", "CL", "KE", "PL", "FI"
    };

    public static readonly string[] CountryCodes3 =
    {
        "CAN", "DEU", "FRA", "JPN", "BRA", "AUS", "ESP", "ITA", "NOR", "SWE", "MEX", "IND", "IRL", "PRT", "NLD", "NZL", "CHL", "KEN", "POL", "FIN"
    };

    public static readonly string[] StreetNames =
    {
        "Maple", "Oak", "Cedar", "Elm", "Pine", "Lake", "Hill", "Park", "Sunset", "River",
        "Willow", "Meadow", "Forest", "Highland", "Spring", "Valley", "Ridge", "Harbor", "Mill", "Church"
    };

    public static readonly string[] StreetSuffixes = { "St", "Ave", "Rd", "Blvd", "Ln", "Dr", "Ct", "Way", "Pl" };

    public static readonly string[] CompanyWords =
    {
        "Acme", "Globex", "Initech", "Umbrella", "Stark", "Wayne", "Hooli", "Vandelay", "Wonka", "Cyberdyne",
        "Tyrell", "Soylent", "Massive", "Dynamic", "Blue Sky", "Northwind", "Contoso", "Fabrikam", "Lumen", "Apex",
        "Pioneer", "Summit", "Vertex", "Nimbus", "Quantum", "Bright", "Silver Oak", "Red Fern", "Harbor", "Atlas"
    };

    public static readonly string[] CompanySuffixes = { "Inc", "LLC", "Ltd", "Corp", "Group", "Labs", "Systems", "Co" };

    public static readonly string[] Domains =
    {
        "example.com", "example.org", "example.net", "mail.test", "demo.test", "sample.io", "fakemail.dev", "inbox.test"
    };

    public static readonly string[] Tlds = { "com", "net", "org", "io", "dev", "test" };

    public static readonly string[] JobTitles =
    {
        "Software Engineer", "Product Manager", "Data Analyst", "Account Executive", "Designer", "Support Specialist",
        "Operations Manager", "Marketing Lead", "QA Engineer", "Sales Associate", "Financial Analyst", "HR Coordinator",
        "DevOps Engineer", "Project Manager", "Research Scientist", "Customer Success Manager"
    };

    public static readonly string[] Colors =
    {
        "red", "blue", "green", "yellow", "purple", "orange", "teal", "black", "white", "gray", "pink", "navy", "olive", "silver"
    };

    public static readonly string[] ProductAdjectives =
    {
        "Ergonomic", "Rustic", "Sleek", "Compact", "Smart", "Wireless", "Deluxe", "Portable", "Classic", "Ultra", "Eco", "Premium"
    };

    public static readonly string[] ProductNouns =
    {
        "Chair", "Lamp", "Keyboard", "Backpack", "Bottle", "Speaker", "Notebook", "Headphones", "Mug", "Watch", "Jacket", "Monitor"
    };

    public static readonly string[] Words =
    {
        "alpha", "amber", "anchor", "apple", "arrow", "atlas", "autumn", "badge", "banner", "basket", "beacon", "birch",
        "blossom", "bolt", "bridge", "bright", "canvas", "canyon", "carbon", "castle", "cedar", "chalk", "circle", "cloud",
        "cobalt", "comet", "copper", "coral", "crystal", "dawn", "delta", "desert", "drift", "echo", "ember", "falcon",
        "feather", "field", "flame", "forest", "frost", "garden", "glacier", "harbor", "hazel", "horizon", "island", "ivory",
        "jade", "jungle", "kernel", "lagoon", "lantern", "lemon", "light", "lunar", "maple", "marble", "meadow", "metro",
        "mist", "nectar", "noble", "north", "ocean", "orbit", "pebble", "pepper", "pixel", "planet", "prairie", "prism",
        "quartz", "quiet", "rapid", "raven", "river", "rocket", "saddle", "sage", "shadow", "signal", "silver", "solar",
        "spark", "spruce", "stone", "storm", "summit", "sunny", "tango", "thunder", "timber", "topaz", "tulip", "valley",
        "velvet", "vivid", "willow", "winter", "wonder", "yonder", "zenith", "zephyr", "a", "an", "to", "of", "in", "on",
        "it", "is", "by", "at", "we", "go", "up", "so", "the", "and", "for", "new", "big", "red", "sun", "sky", "day", "way"
    };

    public static readonly string[] Lorem =
    {
        "lorem", "ipsum", "dolor", "sit", "amet", "consectetur", "adipiscing", "elit", "sed", "do", "eiusmod", "tempor",
        "incididunt", "ut", "labore", "et", "dolore", "magna", "aliqua", "enim", "ad", "minim", "veniam", "quis",
        "nostrud", "exercitation", "ullamco", "laboris", "nisi", "aliquip", "ex", "ea", "commodo", "consequat", "duis",
        "aute", "irure", "in", "reprehenderit", "voluptate", "velit", "esse", "cillum", "fugiat", "nulla", "pariatur",
        "excepteur", "sint", "occaecat", "cupidatat", "non", "proident", "sunt", "culpa", "qui", "officia", "deserunt",
        "mollit", "anim", "id", "est", "laborum"
    };

    /// <summary>Groups of values that belong to the same "enum". A value from a group is replaced by another value from it.</summary>
    public static readonly string[][] EnumGroups =
    {
        new[] { "active", "inactive", "pending", "suspended", "archived" },
        new[] { "open", "closed", "in progress", "resolved", "on hold" },
        new[] { "new", "processing", "shipped", "delivered", "cancelled", "returned" },
        new[] { "paid", "unpaid", "refunded", "overdue", "partial" },
        new[] { "success", "failed", "error", "warning", "skipped" },
        new[] { "low", "medium", "high", "critical" },
        new[] { "male", "female", "non-binary", "other" },
        new[] { "admin", "user", "editor", "viewer", "owner", "guest", "moderator" },
        new[] { "draft", "published", "scheduled", "retired" },
        new[] { "approved", "rejected", "submitted", "under review" },
        new[] { "enabled", "disabled" },
        new[] { "small", "medium", "large", "x-large" },
        new[] { "monthly", "yearly", "weekly", "daily", "quarterly" },
        new[] { "credit", "debit", "cash", "paypal", "wire", "check" },
        new[] { "visa", "mastercard", "amex", "discover" },
        new[] { "basic", "standard", "premium", "enterprise", "free", "pro" },
        new[] { "get", "post", "put", "patch", "delete" },
        new[] { "info", "debug", "warn", "error", "trace", "fatal" },
        new[] { "usd", "eur", "gbp", "jpy", "cad", "aud", "chf" },
        new[] { "en", "fr", "de", "es", "it", "ja", "pt", "nl" },
        new[] { "en-us", "en-gb", "fr-fr", "de-de", "es-es", "ja-jp" },
        new[] { "mon", "tue", "wed", "thu", "fri", "sat", "sun" },
        new[] { "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday" },
        new[] { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december" },
        new[] { "north", "south", "east", "west" },
        new[] { "home", "work", "mobile", "other" },
        new[] { "ok", "created", "accepted", "no content", "bad request", "unauthorized", "forbidden", "not found" },
    };
}
