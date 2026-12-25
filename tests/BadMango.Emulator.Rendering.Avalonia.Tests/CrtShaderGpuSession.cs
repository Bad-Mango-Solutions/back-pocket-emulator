// <copyright file="CrtShaderGpuSession.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia.Tests;

using System.Runtime.InteropServices;

using SkiaSharp;

/// <summary>
/// Owns a current OpenGL context and the Skia <see cref="GRContext"/> used by Explicit GPU tests.
/// </summary>
internal sealed class CrtShaderGpuSession : IDisposable
{
    private readonly GRGlInterface? glInterface;
    private readonly nint eglDisplay;
    private readonly nint eglSurface;
    private readonly nint eglContext;
    private bool disposed;

    private CrtShaderGpuSession(
        GRContext context,
        GRGlInterface? glInterface,
        nint eglDisplay,
        nint eglSurface,
        nint eglContext)
    {
        Context = context;
        this.glInterface = glInterface;
        this.eglDisplay = eglDisplay;
        this.eglSurface = eglSurface;
        this.eglContext = eglContext;
    }

    /// <summary>
    /// Gets the Skia GPU context.
    /// </summary>
    public GRContext Context { get; }

    /// <summary>
    /// Gets a value indicating whether the current GL renderer is hardware accelerated.
    /// </summary>
    public bool IsHardwareAccelerated { get; init; } = true;

    /// <summary>
    /// Creates a GPU session when a current GL context and <see cref="GRContext"/> are available.
    /// </summary>
    /// <returns>The session, or <see langword="null"/> when GPU setup is unavailable.</returns>
    public static CrtShaderGpuSession? TryCreate()
    {
        try
        {
            GRContext? existing = GRContext.CreateGl();
            if (existing is not null)
            {
                return new CrtShaderGpuSession(existing, null, 0, 0, 0)
                {
                    IsHardwareAccelerated = IsHardwareRenderer(),
                };
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or DllNotFoundException
            or EntryPointNotFoundException
            or TypeInitializationException
            or BadImageFormatException)
        {
            // Fall through to the platform offscreen path.
        }

        return OperatingSystem.IsLinux() ? TryCreateLinuxEgl() : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        Context.Dispose();
        glInterface?.Dispose();
        if (eglDisplay != 0)
        {
            Egl.MakeCurrent(eglDisplay, 0, 0, 0);
            if (eglContext != 0)
            {
                Egl.DestroyContext(eglDisplay, eglContext);
            }

            if (eglSurface != 0)
            {
                Egl.DestroySurface(eglDisplay, eglSurface);
            }

            Egl.Terminate(eglDisplay);
        }

        disposed = true;
    }

    private static CrtShaderGpuSession? TryCreateLinuxEgl()
    {
        nint display = 0;
        nint surface = 0;
        nint context = 0;
        GRGlInterface? glInterface = null;
        GRContext? grContext = null;
        try
        {
            display = Egl.GetDisplay(0);
            if (display == 0 || Egl.Initialize(display, out _, out _) == 0)
            {
                return null;
            }

            if (Egl.BindApi(Egl.OpenGlEsApi) == 0)
            {
                Egl.Terminate(display);
                return null;
            }

            int[] configAttribs =
            [
                Egl.SurfaceType, Egl.PbufferBit,
                Egl.RenderableType, Egl.OpenGlEs2Bit,
                Egl.RedSize, 8,
                Egl.GreenSize, 8,
                Egl.BlueSize, 8,
                Egl.AlphaSize, 8,
                Egl.None,
            ];
            nint[] configs = new nint[1];
            int configCount = 0;
            if (Egl.ChooseConfig(display, configAttribs, configs, 1, ref configCount) == 0 || configCount == 0)
            {
                Egl.Terminate(display);
                return null;
            }

            surface = Egl.CreatePbufferSurface(display, configs[0], [Egl.Width, 16, Egl.Height, 16, Egl.None]);
            context = Egl.CreateContext(display, configs[0], 0, [Egl.ContextClientVersion, 2, Egl.None]);
            if (surface == 0 || context == 0 || Egl.MakeCurrent(display, surface, surface, context) == 0)
            {
                DestroyEgl(display, surface, context);
                return null;
            }

            glInterface = GRGlInterface.CreateGles(name => Egl.GetProcAddress(name));
            grContext = glInterface is null ? null : GRContext.CreateGl(glInterface);
            if (grContext is null)
            {
                glInterface?.Dispose();
                DestroyEgl(display, surface, context);
                return null;
            }

            return new CrtShaderGpuSession(grContext, glInterface, display, surface, context)
            {
                IsHardwareAccelerated = IsHardwareRenderer(),
            };
        }
        catch (Exception ex) when (ex is DllNotFoundException
            or EntryPointNotFoundException
            or InvalidOperationException
            or TypeInitializationException
            or BadImageFormatException)
        {
            grContext?.Dispose();
            glInterface?.Dispose();
            DestroyEgl(display, surface, context);
            return null;
        }
    }

    private static bool IsHardwareRenderer()
    {
        nint value = 0;
        try
        {
            value = Egl.GetGlString(0x1F01);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            value = 0;
        }

        if (value == 0)
        {
            try
            {
                value = Egl.GetDesktopGlString(0x1F01);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return true;
            }
        }

        if (value == 0)
        {
            return true;
        }

        string renderer = Marshal.PtrToStringAnsi(value) ?? string.Empty;
        return renderer.IndexOf("llvmpipe", StringComparison.OrdinalIgnoreCase) < 0
            && renderer.IndexOf("softpipe", StringComparison.OrdinalIgnoreCase) < 0
            && renderer.IndexOf("swrast", StringComparison.OrdinalIgnoreCase) < 0
            && renderer.IndexOf("Software", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static void DestroyEgl(nint display, nint surface, nint context)
    {
        if (display == 0)
        {
            return;
        }

        Egl.MakeCurrent(display, 0, 0, 0);
        if (context != 0)
        {
            Egl.DestroyContext(display, context);
        }

        if (surface != 0)
        {
            Egl.DestroySurface(display, surface);
        }

        Egl.Terminate(display);
    }

    private static class Egl
    {
        public const int None = 0x3038;
        public const int RedSize = 0x3024;
        public const int GreenSize = 0x3023;
        public const int BlueSize = 0x3022;
        public const int AlphaSize = 0x3021;
        public const int SurfaceType = 0x3033;
        public const int PbufferBit = 0x0001;
        public const int RenderableType = 0x3040;
        public const int OpenGlEs2Bit = 0x0004;
        public const int Width = 0x3057;
        public const int Height = 0x3056;
        public const int OpenGlEsApi = 0x30A0;
        public const int ContextClientVersion = 0x3098;

        [DllImport("libEGL.so.1", EntryPoint = "eglGetDisplay")]
        public static extern nint GetDisplay(nint displayId);

        [DllImport("libEGL.so.1", EntryPoint = "eglInitialize")]
        public static extern int Initialize(nint display, out int major, out int minor);

        [DllImport("libEGL.so.1", EntryPoint = "eglBindAPI")]
        public static extern int BindApi(int api);

        [DllImport("libEGL.so.1", EntryPoint = "eglChooseConfig")]
        public static extern int ChooseConfig(nint display, int[] attribs, nint[] configs, int configSize, ref int numConfig);

        [DllImport("libEGL.so.1", EntryPoint = "eglCreatePbufferSurface")]
        public static extern nint CreatePbufferSurface(nint display, nint config, int[] attribs);

        [DllImport("libEGL.so.1", EntryPoint = "eglCreateContext")]
        public static extern nint CreateContext(nint display, nint config, nint share, int[] attribs);

        [DllImport("libEGL.so.1", EntryPoint = "eglMakeCurrent")]
        public static extern int MakeCurrent(nint display, nint draw, nint read, nint context);

        [DllImport("libEGL.so.1", EntryPoint = "eglDestroyContext")]
        public static extern int DestroyContext(nint display, nint context);

        [DllImport("libEGL.so.1", EntryPoint = "eglDestroySurface")]
        public static extern int DestroySurface(nint display, nint surface);

        [DllImport("libEGL.so.1", EntryPoint = "eglTerminate")]
        public static extern int Terminate(nint display);

        [DllImport("libEGL.so.1", EntryPoint = "eglGetProcAddress")]
        public static extern nint GetProcAddress([MarshalAs(UnmanagedType.LPStr)] string name);

        [DllImport("libGLESv2.so.2", EntryPoint = "glGetString")]
        public static extern nint GetGlString(int name);

        [DllImport("libGL.so.1", EntryPoint = "glGetString")]
        public static extern nint GetDesktopGlString(int name);
    }
}