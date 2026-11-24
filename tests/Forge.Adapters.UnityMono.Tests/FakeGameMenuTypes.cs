// 控件面夹具：一个菜单面板 + 按钮/开关字段 + AddListener 接线，
// 让扫描器看到“控件 → 标签/处理器/同组”的静态线索；不含任何游戏资源。
// 注意：处理器只改状态标记、不写文本字段，避免额外改变文本候选排名。

namespace FakeGame
{
    public sealed class FakeMenuPanel
    {
        public TMPro.TextMeshProUGUI titleLabel = new();

        public TMPro.TextMeshProUGUI startLabel = new();

        public UnityEngine.UI.Button startButton = new();

        public UnityEngine.UI.Button quitButton = new();

        public UnityEngine.UI.Toggle soundToggle = new();

        public bool started;

        public bool quit;

        public bool soundEnabled;

        public void Wire()
        {
            startButton.onClick.AddListener(OnStart);
            quitButton.onClick.AddListener(OnQuit);
            soundToggle.onValueChanged.AddListener(OnSound);
        }

        private void OnStart()
        {
            started = true;
        }

        private void OnQuit()
        {
            quit = true;
        }

        private void OnSound(bool value)
        {
            soundEnabled = value;
        }
    }
}
