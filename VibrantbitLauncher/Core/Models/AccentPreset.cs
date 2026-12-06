using CommunityToolkit.Mvvm.ComponentModel;

namespace VibrantbitLauncher.Models
{
    /// <summary>
    /// 主题色预设。
    ///
    /// Primary 是主色调（决定按钮、选中项等所有控件的强调色）；
    /// GradientEnd 是渐变终点色，只有在「主题渐变色」开启时才参与显示。
    /// 两个颜色都存成 #AARRGGBB 字符串，与 settings.json 里的字段保持一致。
    /// </summary>
    public sealed class AccentPreset : ObservableObject
    {
        public AccentPreset(string name, string primary, string gradientEnd)
        {
            Name = name;
            Primary = primary;
            GradientEnd = gradientEnd;

            PrimaryColor = Parse(primary);
            GradientEndColor = Parse(gradientEnd);
        }

        /// <summary>预设名，用于提示文本。</summary>
        public string Name { get; }

        /// <summary>主色（#AARRGGBB）。</summary>
        public string Primary { get; }

        /// <summary>渐变终点色（#AARRGGBB）。</summary>
        public string GradientEnd { get; }

        /// <summary>主色，绘制色板用。</summary>
        public Color PrimaryColor { get; }

        /// <summary>渐变终点色。</summary>
        public Color GradientEndColor { get; }

        private bool _isAccentSelected;
        private bool _isGradientSelected;

        /// <summary>是否被选为当前主题色。</summary>
        public bool IsAccentSelected
        {
            get => _isAccentSelected;
            set => SetProperty(ref _isAccentSelected, value);
        }

        /// <summary>是否被选为当前渐变终点色。</summary>
        public bool IsGradientSelected
        {
            get => _isGradientSelected;
            set => SetProperty(ref _isGradientSelected, value);
        }

        private static Color Parse(string hex)
        {
            try
            {
                return Color.Parse(hex);
            }
            catch
            {
                return Color.Parse("#FF0078D4");
            }
        }
    }

    /// <summary>
    /// 内置壁纸选项。
    ///
    /// ImagePath 存的是「应用内相对路径」（形如 /Assets/bg1.png），写进 settings.json 时用这一份，
    /// 换机器 / 改程序集名都不会失效。
    /// </summary>
    public sealed class WallpaperOption
    {
        public WallpaperOption(string name, string imagePath)
        {
            Name = name;
            ImagePath = imagePath;
        }

        public string Name { get; }

        /// <summary>应用内相对路径，用于持久化与实际应用背景。</summary>
        public string ImagePath { get; }
    }
}
