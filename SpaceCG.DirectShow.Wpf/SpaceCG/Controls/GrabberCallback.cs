using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using DirectShowLib;

namespace SpaceCG.Controls
{
    
    internal sealed class GrabberCallback : ISampleGrabberCB
    {
        private readonly DSMediaElement _owner;
        public GrabberCallback(DSMediaElement owner) => _owner = owner;

        public int SampleCB(double sampleTime, IMediaSample pSample)
        {
            return 0;
        }

        public int BufferCB(double sampleTime, IntPtr pBuffer, int bufferLen)
        {
            try
            {
                //Trace.WriteLine($"[{DateTime.Now:hh:mm:ss.fff}] SampleTime:{sampleTime},,,{Thread.CurrentThread.ManagedThreadId}");
                //if (_owner._pending.Count >= MaxQueueFrames) return 0;
                //var copy = new byte[BufferLen];
                //Marshal.Copy(pBuffer, copy, 0, BufferLen);
                //_owner._pending.Enqueue((SampleTime, copy));

                //_owner.Dispatcher.BeginInvoke((Action)(() =>
                //{
                //_owner.RenderBuffer(sampleTime, pBuffer, bufferLen);
                //}));
            }
            catch { /* 绝不把异常抛过 COM 边界 */ }
            return 0;
        }
    }
}
