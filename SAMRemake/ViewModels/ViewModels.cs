using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using SAMRemake.Services;
using SAMRemake.Worker;

namespace SAMRemake.ViewModels
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value))
            {
                return false;
            }
            field = value;
            Raise(name);
            return true;
        }
    }

    public sealed class GameItem : Observable
    {
        private string _name;
        private ImageSource _capsule;
        private bool _capsuleRequested;

        public GameItem(GameEntry entry)
        {
            Entry = entry;
            _name = entry.Name;
        }

        public GameEntry Entry { get; }
        public uint Id => Entry.Id;
        public string Type => Entry.Type;

        public string Name
        {
            get => _name;
            set { if (Set(ref _name, value)) { Entry.Name = value; } }
        }

        public string Initial => string.IsNullOrEmpty(_name) ? "?" : _name.Substring(0, 1).ToUpperInvariant();

        /// <summary>Loaded on first access so only rows that scroll into view download art.</summary>
        public ImageSource Capsule
        {
            get
            {
                if (_capsuleRequested == false)
                {
                    _capsuleRequested = true;
                    _ = LoadCapsuleAsync();
                }
                return _capsule;
            }
        }

        private async System.Threading.Tasks.Task LoadCapsuleAsync()
        {
            var image = await ImageCache.GetAsync(Entry.CapsuleUrl, 184);
            if (image != null)
            {
                _capsule = image;
                Raise(nameof(Capsule));
            }
        }
    }

    public sealed class AchievementItem : Observable
    {
        private readonly AchievementData _data;
        private readonly uint _appId;
        private bool _isUnlocked;
        private ImageSource _iconUnlocked;
        private ImageSource _iconLocked;
        private bool _iconsRequested;

        public event Action Changed;

        public AchievementItem(uint appId, AchievementData data)
        {
            _appId = appId;
            _data = data;
            _isUnlocked = data.IsAchieved;
        }

        public string Id => _data.Id;
        public string Name => _data.Name;
        public string Description => string.IsNullOrWhiteSpace(_data.Description) ? null : _data.Description;
        public bool IsHidden => _data.IsHidden;
        public bool WasUnlocked => _data.IsAchieved;

        /// <summary>Same rule as the original: permission bits 1|2 mean Steam won't let SAM touch it.</summary>
        public bool IsProtected => (_data.Permission & 3) != 0;
        public bool CanChange => IsProtected == false;

        public string UnlockedOn => _data.IsAchieved && _data.UnlockTime > 0
            ? DateTimeOffset.FromUnixTimeSeconds(_data.UnlockTime).LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture)
            : null;

        public bool IsUnlocked
        {
            get => _isUnlocked;
            set
            {
                if (IsProtected || Set(ref _isUnlocked, value) == false)
                {
                    return;
                }
                Raise(nameof(IsChanged));
                Raise(nameof(Icon));
                Raise(nameof(StatusText));
                Changed?.Invoke();
            }
        }

        public bool IsChanged => _isUnlocked != _data.IsAchieved;

        public string StatusText => IsProtected
            ? "Protected by the game"
            : IsChanged
                ? (_isUnlocked ? "Will be unlocked" : "Will be locked")
                : (_isUnlocked ? (UnlockedOn != null ? "Unlocked " + UnlockedOn : "Unlocked") : "Locked");

        public ImageSource Icon
        {
            get
            {
                if (_iconsRequested == false)
                {
                    _iconsRequested = true;
                    _ = LoadIconsAsync();
                }
                return _isUnlocked ? _iconUnlocked : (_iconLocked ?? _iconUnlocked);
            }
        }

        private async System.Threading.Tasks.Task LoadIconsAsync()
        {
            string Url(string file) => string.IsNullOrEmpty(file)
                ? null
                : $"https://cdn.steamstatic.com/steamcommunity/public/images/apps/{_appId}/{file}";

            var unlocked = ImageCache.GetAsync(Url(_data.IconNormal), 96);
            var locked = ImageCache.GetAsync(Url(_data.IconLocked), 96);
            _iconUnlocked = await unlocked;
            _iconLocked = await locked;
            Raise(nameof(Icon));
        }

        public void Revert() => IsUnlocked = _data.IsAchieved;
    }

    public sealed class StatItem : Observable
    {
        private readonly StatData _data;
        private string _text;
        private string _error;

        public event Action Changed;

        public StatItem(StatData data)
        {
            _data = data;
            _text = Format(data.Value);
        }

        public string Id => _data.Id;
        public string DisplayName => string.IsNullOrWhiteSpace(_data.DisplayName) ? _data.Id : _data.DisplayName;
        public bool ShowId => string.Equals(DisplayName, _data.Id, StringComparison.Ordinal) == false;
        public bool IsFloat => _data.IsFloat;
        public bool IsProtected => (_data.Permission & 2) != 0;
        public bool IncrementOnly => _data.IncrementOnly;
        private bool _editable;

        /// <summary>Set by the window from the "Allow editing stats" toggle.</summary>
        public bool Editable
        {
            get => _editable;
            set => Set(ref _editable, value && IsProtected == false);
        }

        public string KindText => _data.IsFloat ? "Decimal" : "Whole number";

        public string Notes
        {
            get
            {
                if (IsProtected) return "Protected by the game";
                if (IncrementOnly) return "Can only go up";
                return null;
            }
        }

        public string Text
        {
            get => _text;
            set
            {
                if (Set(ref _text, value) == false)
                {
                    return;
                }
                Validate();
                Raise(nameof(IsChanged));
                Changed?.Invoke();
            }
        }

        public string Error
        {
            get => _error;
            private set { if (Set(ref _error, value)) { Raise(nameof(HasError)); } }
        }

        public bool HasError => _error != null;

        public bool TryGetValue(out double value)
        {
            var styles = _data.IsFloat ? NumberStyles.Float : NumberStyles.Integer;
            if (double.TryParse(_text, styles, CultureInfo.CurrentCulture, out value) ||
                double.TryParse(_text, styles, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }
            return false;
        }

        private void Validate()
        {
            if (IsProtected)
            {
                Error = _text == Format(_data.Value) ? null : "This stat is protected and can't be changed.";
                return;
            }
            if (TryGetValue(out var value) == false)
            {
                Error = _data.IsFloat ? "Enter a number." : "Enter a whole number.";
                return;
            }
            if (_data.IsFloat == false && (value < int.MinValue || value > int.MaxValue))
            {
                Error = "That number is too large.";
                return;
            }
            Error = null;
        }

        public bool IsChanged => TryGetValue(out var v) && v.Equals(_data.Value) == false;

        public StatChange ToChange()
        {
            TryGetValue(out var value);
            return new StatChange { Id = _data.Id, IsFloat = _data.IsFloat, Value = value };
        }

        public void Revert() => Text = Format(_data.Value);

        private string Format(double value) => _data.IsFloat
            ? value.ToString("0.#####", CultureInfo.CurrentCulture)
            : ((long)value).ToString(CultureInfo.CurrentCulture);
    }
}
