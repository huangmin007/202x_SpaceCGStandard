using System;
using System.Windows;
using DirectShowLib;
using SharpDX.Direct3D9;
using SpaceCG.Extensions;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 DirectShow 多媒体播放对象。
    /// </summary>
    public sealed partial class DSMediaElement : AVMediaElement
    {
        private FilterGraph __filterGraph;

        internal DeviceEx _D3D9Device => D3D9DeviceEx;

        internal Surface _D3D9Surface => _D3D9Surface;

        /// <inheritdoc /> 
        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);
        }
        /// <inheritdoc /> 
        protected override void OnUnloaded(RoutedEventArgs e)
        {
            base.OnUnloaded(e);
        }
        /// <inheritdoc /> 
        protected override void UpdateDesignModePreview()
        {
            //base.UpdateDesignModePreview();
        }
        /// <inheritdoc /> 
        protected override void OpenMediaSource()
        {
            //base.OpenMediaSource();
        }

        private void OpenLocalSource(string fileName)
        {

        }

        private void OpenNetworkSource(string fileName)
        {
        }

        private void OpenLiveSource(string fileName)
        {

        }
    }
}
