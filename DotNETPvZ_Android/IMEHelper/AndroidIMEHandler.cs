using Android.Views;
using Android.Text;
using Android.Views.InputMethods;
using AG = Android.Graphics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input.Touch;
using Android.Widget;
using Android.App;
using Android.Graphics;
using Microsoft.Xna.Framework.Input;

namespace MonoGame.IMEHelper
{
    public class AndroidGameActivityIME : AndroidGameActivity, ViewTreeObserver.IOnGlobalLayoutListener
    {
        public static AndroidGameActivityIME Instance;

        public AndroidGameActivityIME()
        {
            Instance = this;
        }

        private AG.Point _ScreenSize = new AG.Point();
        public AG.Point ScreenSize
        {
            get { return _ScreenSize; }
            private set { _ScreenSize = value; }
        }
        public Rect _KeyboardRect = new Rect();
        public Rect KeyboardRect
        {
            get { return _KeyboardRect; }
            private set { _KeyboardRect = value; }
        }
        public int KeyboardHeight { get { return KeyboardRect.Height(); } }

        public virtual void OnGlobalLayout()
        {
            WindowManager.DefaultDisplay.GetSize(ScreenSize);
            Window.DecorView.GetWindowVisibleDisplayFrame(KeyboardRect);
        }
    }

    public class AndroidIMEHandler : IMEHandler
    {
        private const int IME_FLAG_NO_EXTRACT_UI = 0x10000000;

        private AndroidGameActivityIME GameActivityIME { get { return AndroidGameActivityIME.Instance; } }
        private EditText editText;
        private InputMethodManager inputMethodManager;

        private AG.Point ScreenSize { get { return GameActivityIME.ScreenSize; } }
        private Rect KeyboardRect { get { return GameActivityIME.KeyboardRect; } }

        public override int VirtualKeyboardHeight { get { return GameActivityIME.KeyboardHeight; } }

        public AndroidIMEHandler(Game game, bool showDefaultIMEWindow = false) : base(game, showDefaultIMEWindow)
        {
        }

        public override bool Enabled { get; protected set; }

        public override void PlatformInitialize()
        {
            if (GameActivityIME == null)
                throw new System.Exception("You have to change Activity's base class to AndroidGameActivityIME before initializing IMEHandler.");

            inputMethodManager = (InputMethodManager)GameActivityIME.GetSystemService(Activity.InputMethodService);

            // .NET for Android: view creation / add / focus listeners must run on the UI thread.
            // The game loop runs on its own thread, so marshal everything through RunOnUiThread.
            GameActivityIME.RunOnUiThread(() => {
                editText = new EditText(GameActivityIME);
                editText.SetMaxLines(1);
                editText.InputType = InputTypes.ClassText;
                editText.ImeOptions = (ImeAction)((int)(ImeAction.Done) | IME_FLAG_NO_EXTRACT_UI);
                editText.SetBackgroundColor(AG.Color.Transparent);

                var layoutParams = new RelativeLayout.LayoutParams(LinearLayout.LayoutParams.MatchParent, LinearLayout.LayoutParams.WrapContent);
                layoutParams.TopMargin = -200; // Move editText view off from screen.
                GameActivityIME.AddContentView(editText, layoutParams);

                GameActivityIME.CurrentFocus?.ViewTreeObserver?.AddOnGlobalLayoutListener(GameActivityIME);
                editText.TextChanged += EditText_TextChanged;
                editText.KeyPress += EditText_KeyPress;
                Android.Util.Log.Info("PVZ-IME", "PlatformInitialize: attached=" + editText.IsAttachedToWindow + " parent=" + (editText.Parent?.GetType().Name ?? "null"));
                // 测试钩子：广播 net.mnjs.pvzcsharp.mod.DEBUG_TEXT --es text <文本> 可模拟一次 IME 提交，
                // 用于无键盘环境（模拟器按键注入受限）下回归验证输入链路。
                // Android 13(API33)+ / targetSdk 33+ 要求动态注册非系统广播时显式给出 RECEIVER_EXPORTED 或 RECEIVER_NOT_EXPORTED；
                // 否则在 Android 14+（尤其 16/API36）直接抛 SecurityException 导致启动崩溃。
                // 此广播仅用于本机 adb 调试 IME 提交（net.mnjs.pvzcsharp.mod.DEBUG_TEXT），无需其它应用访问，使用 NOT_EXPORTED。
                var imeTestReceiver = new DebugTextReceiver(this);
                var imeTestFilter = new Android.Content.IntentFilter(DebugTextReceiver.Action);
                if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.Tiramisu)
                    GameActivityIME.RegisterReceiver(imeTestReceiver, imeTestFilter, Android.Content.ReceiverFlags.NotExported);
                else
                    GameActivityIME.RegisterReceiver(imeTestReceiver, imeTestFilter);
            });
        }

        private void EditText_KeyPress(object sender, View.KeyEventArgs e)
        {
            if (e.Event.Action == KeyEventActions.Down && e.KeyCode == Keycode.Del)
            {
                var key = Keys.Back;
                OnTextInput(new TextInputEventArgs((char)key, key));
            }
        }

        private void EditText_TextChanged(object sender, TextChangedEventArgs e)
        {
            Android.Util.Log.Info("PVZ-IME", "TextChanged: '" + e.Text + "'");
            foreach (var c in e.Text)
                OnTextInput(new TextInputEventArgs(c, KeyboardUtil.ToXna(c)));

            editText.TextChanged -= EditText_TextChanged;
            editText.Text = string.Empty;
            editText.TextChanged += EditText_TextChanged;
        }

        public override void StartTextComposition()
        {
            if (Enabled)
                return;

            Enabled = true;
            GameActivityIME.RunOnUiThread(() => {
                if (editText == null)
                    return;
                editText.RequestFocus();
                inputMethodManager?.ShowSoftInput(editText, ShowFlags.Implicit);
                Android.Util.Log.Info("PVZ-IME", "StartTextComposition: attached=" + editText.IsAttachedToWindow + " hasFocus=" + editText.HasFocus + " windowToken=" + (editText.WindowToken != null));
            });
        }

        public override void StopTextComposition()
        {
            if (!Enabled)
                return;

            Enabled = false;
            GameActivityIME.RunOnUiThread(() => {
                var focus = GameActivityIME.CurrentFocus;
                if (focus != null)
                    inputMethodManager?.HideSoftInputFromWindow(focus.WindowToken, HideSoftInputFlags.NotAlways);
            });
        }

        const int KeyboardHideOffset = 80;

        public override void Update(GameTime gameTime)
        {
            TouchCollection touchCollection = TouchPanel.GetState();
            foreach (TouchLocation touchLocation in touchCollection)
            {
                if (TouchLocationState.Pressed == touchLocation.State)
                {
                    if (touchLocation.Position.Y < ((ScreenSize.Y - VirtualKeyboardHeight) - KeyboardHideOffset))
                        StopTextComposition();
                }
            }
        }

        /// <summary>模拟一次 IME 提交（仅测试用）。</summary>
        public void SimulateText(string text)
        {
            GameActivityIME.RunOnUiThread(() => {
                if (editText != null)
                    editText.Text = text;
            });
        }

        class DebugTextReceiver : Android.Content.BroadcastReceiver
        {
        public const string Action = "net.mnjs.pvzcsharp.mod.DEBUG_TEXT";
            private readonly AndroidIMEHandler _handler;
            public DebugTextReceiver(AndroidIMEHandler handler) { _handler = handler; }
            public override void OnReceive(Android.Content.Context context, Android.Content.Intent intent)
            {
                _handler?.SimulateText(intent?.GetStringExtra("text") ?? string.Empty);
            }
        }
    }
}
