using VibrantbitLauncher.Models;

namespace VibrantbitLauncher.ViewModels.Windows
{
    /// <summary>
    /// 主窗口相关的共享状态。旧版本里这里塞满了壁纸 / 主题 / 材质逻辑，
    /// 自绘界面把这些都交给 <see cref="Shell"/>，只保留被业务层直接读写的 <see cref="MainModel"/>。
    /// </summary>
    public class MainWindowViewModel : ObservableObject
    {
        private static MainModel _mainModel = new();

        public static MainModel MainModel
        {
            get => _mainModel;
            set => _mainModel = value;
        }
    }
}
