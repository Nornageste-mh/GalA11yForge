namespace UnityEngine
{
    /// <summary>
    /// 测试夹具里的 <c>UnityEngine.KeyCode</c> 子集：数值与真实 Unity 必须一致，
    /// 供 <c>UnityKeyNames.TryDescribeKeyCode</c> 的 IL 常量映射复核
    /// （F5=286、Escape=27、Tab=9、UpArrow=273、Keypad8=264、Mouse0=323）。
    /// </summary>
    public enum KeyCode
    {
        None = 0,
        Backspace = 8,
        Tab = 9,
        Return = 13,
        Escape = 27,
        Space = 32,
        Delete = 127,
        A = 97,
        Keypad8 = 264,
        UpArrow = 273,
        F1 = 282,
        F5 = 286,
        Mouse0 = 323,
    }

    /// <summary>
    /// 夹具用的 <c>UnityEngine.Input</c> 桩。方法体只返回 false —— 我们只静态扫描调用点与
    /// KeyCode 常量，不执行游戏代码；字符串重载故意保留，用来验证静态扫描不会把它猜成按键。
    /// </summary>
    public static class Input
    {
        public static bool GetKey(KeyCode key) => false;

        public static bool GetKeyDown(KeyCode key) => false;

        public static bool GetKeyUp(KeyCode key) => false;

        public static bool GetKey(string name) => false;
    }
}

namespace FakeGame
{
    /// <summary>IL 键盘常量扫描夹具：按键 KeyCode 以编译期常量写死在方法体里。</summary>
    public static class KeyboardProbe
    {
        public static bool PollAny()
        {
            return UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F5) ||
                   UnityEngine.Input.GetKey(UnityEngine.KeyCode.Escape) ||
                   UnityEngine.Input.GetKeyUp(UnityEngine.KeyCode.Tab);
        }

        public static bool Move()
        {
            return UnityEngine.Input.GetKey(UnityEngine.KeyCode.UpArrow);
        }

        public static bool Named()
        {
            return UnityEngine.Input.GetKey("space");
        }
    }
}
