namespace GalleryOrganizer;

/// <summary>The fields of a gallery or an image that can be copied. Dates keep Cove's precision as an int.</summary>
public sealed record Fields(
    int? StudioId,
    DateOnly? Date,
    int DatePrecision,
    string? Photographer,
    string? Code,
    string? Details,
    IReadOnlyCollection<int> PerformerIds,
    IReadOnlyCollection<int> TagIds,
    bool Organized = false);

/// <summary>What copying a gallery's fields changes on one image. Null members stay as they are.</summary>
public sealed record ImageChange(
    int? StudioId = null,
    DateOnly? Date = null,
    int? DatePrecision = null,
    string? Photographer = null,
    string? Code = null,
    string? Details = null)
{
    public IReadOnlyList<int> AddPerformerIds { get; init; } = [];
    public IReadOnlyList<int> AddTagIds { get; init; } = [];

    public bool IsEmpty => StudioId is null && Date is null && Photographer is null && Code is null && Details is null
        && AddPerformerIds.Count == 0 && AddTagIds.Count == 0;
}

/// <summary>Works out what a gallery's metadata changes on one of its images. Has no Cove dependency.</summary>
public static class CopyPlanner
{
    public static ImageChange? Plan(Fields gallery, Fields image, CopyOptions options)
    {
        if (options.SkipOrganized && image.Organized)
            return null;

        bool Take<T>(bool enabled, T? from, T? to, Func<T?, bool> isEmpty)
            => enabled && !isEmpty(from) && (options.Overwrite || isEmpty(to)) && !EqualityComparer<T?>.Default.Equals(from, to);

        static bool NoText(string? value) => string.IsNullOrWhiteSpace(value);

        var takeDate = options.Date && gallery.Date is not null
            && (options.Overwrite || image.Date is null)
            && (gallery.Date != image.Date || gallery.DatePrecision != image.DatePrecision);

        var change = new ImageChange(
            StudioId: Take(options.Studio, gallery.StudioId, image.StudioId, id => id is null) ? gallery.StudioId : null,
            Date: takeDate ? gallery.Date : null,
            DatePrecision: takeDate ? gallery.DatePrecision : null,
            Photographer: Take(options.Photographer, gallery.Photographer, image.Photographer, NoText) ? gallery.Photographer : null,
            Code: Take(options.Code, gallery.Code, image.Code, NoText) ? gallery.Code : null,
            Details: Take(options.Details, gallery.Details, image.Details, NoText) ? gallery.Details : null)
        {
            AddPerformerIds = options.Performers ? gallery.PerformerIds.Except(image.PerformerIds).Order().ToList() : [],
            AddTagIds = options.Tags ? gallery.TagIds.Except(image.TagIds).Order().ToList() : [],
        };
        return change.IsEmpty ? null : change;
    }
}
