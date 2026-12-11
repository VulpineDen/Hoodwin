internal sealed partial class SetupController
{
    internal OpenClawChannel? PickerClaw => _pickerChannel as OpenClawChannel;
    internal OpenClawChannel? ActiveClaw => provider is OpenClawProvider claw ? claw.Channel : null;
    internal int DraftImageBudget
    {
        get
        {
            if (ActiveClaw is not { } channel) return ImageSelection.MaxBytes;
            if (games?.Current?.Name is not { Length: > 0 } game) return 0;
            return OpenClawPayload.ImageBudget(channel, GameMessagePrefix.Combine(GameMessagePrefix.ForProcess(game), conversation?.Draft ?? ""));
        }
    }
}
