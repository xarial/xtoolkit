//*********************************************************************
//xToolkit
//Copyright(C) 2026 Xarial Pty Limited
//Product URL: https://xtoolkit.xarial.com
//License: https://xtoolkit.xarial.com/license/
//*********************************************************************

using System;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Xarial.XToolkit.Wpf.Dialogs;
using static Xarial.XToolkit.Wpf.Services.BackgroundProgressWindowNative;

namespace Xarial.XToolkit.Wpf.Services
{
    /// <summary>
    /// Service to display progress message in background thread
    /// </summary>
    /// <typeparam name="T">Type of the progress window</typeparam>
    public interface IBackgroundProgressWindow<T> : IDisposable
        where T : Window
    {
        /// <summary>
        /// Raised when window is closed
        /// </summary>
        event Action<T> Closed;

        /// <summary>
        /// Window
        /// </summary>
        /// <remarks>Window is owned by the background thread and must only be accessed within the <see cref="BeginInvoke(Action{T})"/></remarks>
        T Window { get; }

        /// <summary>
        /// Invoke the window update status
        /// </summary>
        /// <param name="action">Action to invoke</param>
        /// <returns>Dispatcher operation</returns>
        /// <remarks>Action is not invoked if window is already closed</remarks>
        DispatcherOperation BeginInvoke(Action<T> action);
    }

    internal static class BackgroundProgressWindowNative
    {
        internal const uint SWP_NOSIZE = 0x0001;
        internal const uint SWP_NOZORDER = 0x0004;
        internal const uint SWP_NOACTIVATE = 0x0010;

        internal const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        internal const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        internal const uint GA_ROOTOWNER = 3;
        internal const int GWL_EXSTYLE = -20;
        internal const int WS_EX_TOPMOST = 0x00000008;
        internal const uint SWP_NOMOVE = 0x0002;

        internal static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        internal static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        internal delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        internal static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        internal static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        internal static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        internal static extern IntPtr HungWindowFromGhostWindow(IntPtr hWnd);
    }

    /// <inheritdoc/>
    public class BackgroundProgressWindow<T> : IBackgroundProgressWindow<T>
        where T : Window
    {
        /// <inheritdoc/>
        public event Action<T> Closed;

        private const int SHUTDOWN_TIMEOUT = 1000;
        private const double OFF_SCREEN_POS = -32000;

        /// <inheritdoc/>
        public T Window { get; private set; }

        private readonly Thread m_Thread;
        private readonly Dispatcher m_Dispatcher;

        private IntPtr m_Handle;
        private IntPtr m_ParentRootHandle;
        private IntPtr m_ForegroundHook;
        private bool m_IsTopmost;

        private volatile bool m_IsClosed;
        private bool m_IsDisposed;

        private readonly WinEventDelegate m_ForegroundChangedProc;

        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="wndFact">Window creation factory</param>
        /// <param name="parent">Parent window of the progress window or null</param>
        /// <remarks>Window factory is called on the background thread.
        /// Window is not owned by the parent (to keep it responsive while the parent's thread is blocked); instead it is displayed topmost and centered over the parent</remarks>
        public BackgroundProgressWindow(Func<T> wndFact, IParentWindow parent = null)
        {
            if (wndFact == null)
            {
                throw new ArgumentNullException(nameof(wndFact));
            }

            m_ForegroundChangedProc = OnForegroundChanged;

            var parentHandle = parent.InvokeOnWindowThread(() => parent.IsValidWindow() ? parent.Handle : IntPtr.Zero);

            Exception initErr = null;
            Dispatcher disp = null;

            using (var ready = new ManualResetEventSlim())
            {
                m_Thread = new Thread(() =>
                {
                    try
                    {
                        disp = Dispatcher.CurrentDispatcher;
                        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(disp));
                        disp.UnhandledException += OnDispatcherUnhandledException;

                        Window = wndFact.Invoke();

                        if (Window != null)
                        {
                            Window.Closed += OnWindowClosed;

                            Show(parentHandle);
                        }
                        else 
                        {
                            throw new NullReferenceException("Window factory returned null");
                        }
                    }
                    catch (Exception ex)
                    {
                        initErr = ex;
                    }
                    finally
                    {
                        ready.Set();
                    }

                    if (initErr == null)
                    {
                        Dispatcher.Run();
                    }
                    else
                    {
                        disp?.InvokeShutdown();
                    }
                });

                m_Thread.SetApartmentState(ApartmentState.STA);
                m_Thread.IsBackground = true;
                m_Thread.Start();

                ready.Wait();
            }

            if (initErr != null)
            {
                ExceptionDispatchInfo.Capture(initErr).Throw();
            }

            m_Dispatcher = disp;
        }

        /// <summary>
        /// Show window
        /// </summary>
        /// <param name="parentHandle"></param>
        protected virtual void Show(IntPtr parentHandle)
        {
            if (parentHandle != IntPtr.Zero)
            {
                var parentRect = default(RECT);

                if (Window.WindowStartupLocation == WindowStartupLocation.CenterOwner) 
                {
                    Window.WindowStartupLocation = WindowStartupLocation.Manual;

                    Window.Left = double.NaN;
                    Window.Top = double.NaN;
                }

                var center = Window.WindowStartupLocation == WindowStartupLocation.Manual
                    && double.IsNaN(Window.Left) && double.IsNaN(Window.Top)
                    && !IsIconic(parentHandle)
                    && GetWindowRect(parentHandle, out parentRect);

                if (center)
                {
                    //NOTE: displaying off-screen first as the size of the window is only known once shown (e.g. SizeToContent)
                    Window.Left = OFF_SCREEN_POS;
                    Window.Top = OFF_SCREEN_POS;
                }

                Window.Show();

                m_Handle = new WindowInteropHelper(Window).Handle;

                if (center)
                {
                    if (GetWindowRect(m_Handle, out var wndRect))
                    {
                        var x = parentRect.Left + (parentRect.Right - parentRect.Left - (wndRect.Right - wndRect.Left)) / 2;
                        var y = parentRect.Top + (parentRect.Bottom - parentRect.Top - (wndRect.Bottom - wndRect.Top)) / 2;

                        SetWindowPos(m_Handle, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                    }
                }

                if (!Window.Topmost)
                {
                    SetTop(parentHandle);
                }
            }
            else 
            {
                Window.Show();
            }
        }

        /// <inheritdoc/>
        public DispatcherOperation BeginInvoke(Action<T> action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            return m_Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!m_IsClosed)
                {
                    action.Invoke(Window);
                }
            }));
        }

        /// <summary>
        /// Called when unhandled exception is thrown on the thread of the progress window
        /// </summary>
        /// <param name="ex">Exception</param>
        /// <remarks>Exceptions are handled by default to prevent the process termination</remarks>
        protected virtual void OnUnhandledException(Exception ex)
        {
        }

        private void SetTop(IntPtr parentHandle)
        {
            m_ParentRootHandle = GetAncestor(parentHandle, GA_ROOTOWNER);

            m_ForegroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, m_ForegroundChangedProc, 0, 0, WINEVENT_OUTOFCONTEXT);

            if (m_ForegroundHook != IntPtr.Zero)
            {
                UpdateZOrder(GetForegroundWindow());
            }
            else 
            {
                throw new Exception("Failed to install foreground event hook");
            }
        }

        private void OnForegroundChanged(IntPtr hWinEventHook, uint eventType, IntPtr hWnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime)
            => UpdateZOrder(hWnd);

        private void UpdateZOrder(IntPtr foregroundHandle)
        {
            var isParentActive = IsParentActive(foregroundHandle);

            if (isParentActive != m_IsTopmost)
            {
                if (isParentActive)
                {
                    SetWindowPos(m_Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
                else
                {
                    SetWindowPos(m_Handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

                    if (foregroundHandle != IntPtr.Zero && (GetWindowLong(foregroundHandle, GWL_EXSTYLE) & WS_EX_TOPMOST) == 0)
                    {
                        SetWindowPos(m_Handle, foregroundHandle, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    }
                }

                m_IsTopmost = isParentActive;
            }
        }

        private bool IsParentActive(IntPtr foregroundHandle)
        {
            var isActive = false;

            if (foregroundHandle != IntPtr.Zero)
            {
                var rootHandle = GetAncestor(foregroundHandle, GA_ROOTOWNER);

                if (rootHandle == m_ParentRootHandle || rootHandle == m_Handle)
                {
                    isActive = true;
                }
                else
                {
                    var hungHandle = HungWindowFromGhostWindow(foregroundHandle);

                    if (hungHandle != IntPtr.Zero)
                    {
                        isActive = GetAncestor(hungHandle, GA_ROOTOWNER) == m_ParentRootHandle;
                    }
                }
            }

            return isActive;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;

            try
            {
                OnUnhandledException(e.Exception);
            }
            catch
            {
            }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            m_IsClosed = true;
            
            Window.Closed -= OnWindowClosed;

            if (m_ForegroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(m_ForegroundHook);
                m_ForegroundHook = IntPtr.Zero;
            }

            Closed?.Invoke(Window);
        }

        /// <summary>
        /// Disposing the background window service
        /// </summary>
        public void Dispose()
        {
            if (!m_IsDisposed)
            {
                m_IsDisposed = true;

                if (!m_Dispatcher.HasShutdownStarted)
                {
                    m_Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!m_IsClosed)
                        {
                            Window.Close();
                        }
                    }));

                    m_Dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                }

                if (Thread.CurrentThread != m_Thread)
                {
                    m_Thread.Join(SHUTDOWN_TIMEOUT);
                }
            }
        }
    }
}