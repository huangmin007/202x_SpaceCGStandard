using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using SpaceCG.Controls;

namespace Z_TestSDX
{
    /// <summary>
    /// MainWindow.xaml 的交互逻辑
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
        }

        //private MEMediaElement meElement;


        /// <summary>数字键 1/2/3 切换示例：1=摄像头(SourceReader) 2=MediaEngine播放 3=桌面捕获</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            Trace.WriteLine($"OnKeyDown::{e.Key}");
            switch (e.Key)
            {
                case Key.D1:
                    var endpoints = AudioEndpointEnumerator.GetRenderEndpoints(AudioDeviceState.Active);
                    meElement.AudioEndpointId = endpoints[0].Id;
                    break;

                case Key.D2:
                    var endpoints2 = AudioEndpointEnumerator.GetRenderEndpoints(AudioDeviceState.Active);
                    meElement.AudioEndpointId = endpoints2[2].Id;
                    break;

                case Key.D3:
                    break;

                case Key.D6:
                    break;

                case Key.D7:
                    break;

                case Key.D8:
                    break;

                case Key.D9:
                    break;

                case Key.D5:
                    break;

                case Key.D4:
                    break;

                case Key.D0:
                    //meElement.SetBackBuffer(IntPtr.Zero);
                    break;

                case Key.NumPad0:
                    //meElement.Test();
                    meElement.RenderColor(Colors.Green);
                    break;
                case Key.NumPad1:
                    meElement.MediaSource = new Uri("D:\\Videos\\TestVideo\\video\\loop\\2_1.mp4");
                    break;
                case Key.NumPad2:
                    meElement.MediaSource = new Uri("D:\\Videos\\TestVideo\\Brain.mov");
                    //meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\video\\loop\\3_1.mp4");
                    break;
                case Key.NumPad3:
                    //meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\1080P_Test2.mp4");                
                    meElement.MediaSource = new Uri("D:\\Videos\\TestVideo\\1080P_Test2.mp4");
                    break;
                case Key.NumPad4:
                    meElement.MediaSource = new Uri("D:\\Pictures\\Resources\\zh-CN.jpg\\0.Page_Content_CN.jpg");
                    break;
                case Key.NumPad5:
                    meElement.MediaSource = new Uri("D:\\Videos\\TestVideo\\images\\test_8192.jpg");
                    break;
                case Key.NumPad6:
                    meElement.MediaSource = new Uri("D:\\Videos\\TestVideo\\images\\拼图.png");
                    break;
                case Key.NumPad7:
                    meElement.MediaSource = new Uri("C:\\Users\\Public\\Music\\281089.mp3");
                    break;
                case Key.NumPad8:
                    meElement.MediaSource = new Uri("C:\\Users\\Public\\Music\\281116.mp3");
                    break;
                case Key.NumPad9:
                    meElement.MediaSource = new Uri("C:\\Users\\Public\\Music\\3600801.wav");
                    break;

                case Key.Space:
                    if (meElement.IsPaused) meElement.Play();
                    else meElement.Pause();
                    break;

                case Key.T:
                    meElement.Stop();
                    break;

                case Key.R:
                    meElement.Play();
                    break;

                case Key.E:
                    meElement.Seek(TimeSpan.FromSeconds(3.0));
                    break;

                case Key.W:
                    meElement.PlaybackRate = 1.0;
                    break;

                case Key.Y:
                    //meElement.Test();
                    //meElement.RenderColor(Color.FromArgb(0x70, 0x00, 0xFF, 0x00));
                    break;

                case Key.Right:
                    meElement.FrameStep(true);
                    break;
                case Key.Left:
                    meElement.FrameStep(false);
                    break;

                case Key.Enter:
                    //meElement.SaveCurrentFrame("D:/test.png");
                    var bmp = meElement.CaptureCurrentFrame();
                    Image_test.Source = bmp;
                    //bmp.Save("D:/test.png");
                    break;

                case Key.P:
                    //if (Image_test.Source is BitmapSource bs)
                    //    meElement.RenderBitmapSource(bs);
                    //meElement.CancelTimelineMarkerTimer();
                    break;

                case Key.O:
                    break;
            }
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            var uri = new Uri($"https://h66.net/1.mp4/1.jpg");
            Trace.WriteLine($"{uri.IsFile},,{uri.LocalPath},,{uri.AbsoluteUri}");

            var endpoints = AudioEndpointEnumerator.GetRenderEndpoints(AudioDeviceState.Active);
            foreach (var endpoint in endpoints)
            {
                //Trace.WriteLine(endpoint);
            }

            meElement?.MarkerTimes.AddRange(new double[] { 2.0, 4.5, 5.5 });
        }
    }
}
