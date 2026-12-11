using System.Reflection;

// Fixture access to in-flight capture and preview state during native-window races.
internal static class OverlayImageFixture
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static object ImageSession(this OverlayController controller) =>
        typeof(OverlayController).GetField("images", Instance)!.GetValue(controller)!;

    internal static T ImageField<T>(this OverlayController controller, string name)
    {
        var session = controller.ImageSession();
        return (T)session.GetType().GetField(name, Instance)!.GetValue(session)!;
    }

    internal static void SetImageField(this OverlayController controller, string name, object value)
    {
        var session = controller.ImageSession();
        session.GetType().GetField(name, Instance)!.SetValue(session, value);
    }

    internal static object? ImageCommand(this OverlayController controller, string name, params object?[] arguments)
    {
        var session = controller.ImageSession();
        return session.GetType().GetMethod(name, Instance)!.Invoke(session, arguments);
    }
}
