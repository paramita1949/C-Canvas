using ImageColorChanger.Database.Models;

namespace ImageColorChanger.Services.Automation
{
    public sealed record CanvasMcpSlideEditDraft(string DraftId, TextProject Project, Slide Slide, string SourceStateSha256, double Width, double Height);
}
