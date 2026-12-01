internal class GameFoxForm : Form
{
    internal static Icon ApplicationIcon { get; } = new(typeof(GameFoxForm), "GameFox.Assets.GameFox.ico");

    public GameFoxForm() => Icon = ApplicationIcon;
}
