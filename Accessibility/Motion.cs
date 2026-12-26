using System.ComponentModel;
using System.Windows;

namespace SlideVoice.Accessibility;

/// <summary>
/// Включает и выключает анимацию интерфейса (ГОСТ Р 52872-2019, п. 2.3.3 —
/// анимацию, запускаемую действиями пользователя, можно отключить).
/// Анимация работает, только если она включена и в настройках программы,
/// и в Windows («Параметры → Специальные возможности → Визуальные эффекты → Эффекты анимации»).
/// Шаблоны элементов привязываются к <see cref="Enabled"/> через <see cref="Instance"/>.
/// </summary>
public sealed class Motion : INotifyPropertyChanged
{
    public static Motion Instance { get; } = new();

    private bool _enabled = true;

    private Motion() { }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Можно ли сейчас показывать анимацию.</summary>
    public bool Enabled
    {
        get => _enabled;
        private set
        {
            if (_enabled == value) return;
            _enabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
        }
    }

    /// <summary>Сокращённая запись для кода: <c>Motion.IsOn</c>.</summary>
    public static bool IsOn => Instance.Enabled;

    /// <summary>Применяет настройку пользователя с учётом системного параметра Windows.</summary>
    public static void Apply(bool userWantsAnimation) =>
        Instance.Enabled = userWantsAnimation && SystemParameters.ClientAreaAnimation;
}
