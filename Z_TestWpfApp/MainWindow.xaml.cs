using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Ports;
using System.Linq;
using System.Runtime.Remoting.Contexts;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HidSharp;
using NModbus;
using SharpDX.MediaFoundation;
using SpaceCG;
using SpaceCG.Controls;
using SpaceCG.Device;
using SpaceCG.Diagnostics;
using SpaceCG.Extensions;
using SpaceCG.Generic;
using SpaceCG.IO;
using SpaceCG.NModbus;
using SpaceCG.NModbus.Data;
using SpaceCG.Controls;
using Trace = System.Diagnostics.Trace;

namespace Z_TestWpfApp
{
    /// <summary>
    /// MainWindow.xaml 的交互逻辑
    /// </summary>
    public partial class MainWindow : Window
    {
        //RpcServerBase rpcServer;

        ZipArchive zipArchive;
        private readonly ConcurrentDictionary<int, string> BitmapFiles = new ConcurrentDictionary<int, string>();

        private DemoControlManager demoControlManager;
        private DeviceWatcher _monitor;

        private IModbusMaster _master;
        private ModbusSynchronizer _modbusSynchronizer;

        private SerialPort _serialPort;
        private ElementOverlayWindow _foregroundWindow;

        private string _videoPath = "D:\\Videos\\TestVideo\\Demo_4k.mp4";
        //private string _videoPath = "D:\\Videos\\TestVideo\\1.mov"; //4K_Alpha.mov
        //private string _videoPath = "D:\\Videos\\TestVideo\\Brain.mov";

        public MainWindow()
        {
            InitializeComponent();
            MediaManager.Startup();
            Trace.Listeners.Add(new LoggerTraceListener(true));

            demoControlManager = new DemoControlManager(this);

            var btn = new Button()
            {
                Width = 100,
                Height = 100,
            };
            btn.Click += (s0, e0) =>
            {
                Trace.WriteLine("Hello World!");
            };
            _foregroundWindow = new ElementOverlayWindow(button0);
            //_foregroundWindow.OverlayContent = btn;
            //_foregroundWindow.Show();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            zipArchive?.Dispose();

            _monitor?.Dispose();

            _modbusSynchronizer?.Dispose();
            _master?.Dispose();

            _serialPort?.Dispose();


            MediaManager.Shutdown();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            Trace.TraceInformation($"Key: {e.Key}");
            
            switch (e.Key)
            {
                case Key.D0:
                    imageSeq.Seek(99);
                    break;
                case Key.D1:
                    imageSeq.Seek(3);
                    break;

                case Key.D2:
                    imageSeq.AutoPlay = false;
                    //imageSeq.FilePath = "D:\\SpaceCG\\0A_Projects\\2024\\2024_WPF_Animation\\WPF_Animation\\WpfApp_KFs\\bin\\Debug\\net6.0-windows\\出场序列帧";
                    imageSeq.FilePath = "D:\\SpaceCG\\0A_Projects\\2024\\2024_WPF_Animation\\WPF_Animation\\WpfApp_KFs\\bin\\Debug\\net6.0-windows\\Car_KFs";
                    break;

                case Key.D3:
                    imageSeq.AutoPlay = true;
                    imageSeq.FilePath = "D:\\SpaceCG\\0A_Projects\\2024\\2024_WPF_Animation\\WPF_Animation\\WpfApp_KFs\\bin\\Debug\\net6.0-windows\\Car_KFs.zip";
                    break;

                case Key.Space:
                    if (imageSeq.IsPlaying)
                        imageSeq.Pause();
                    else
                        imageSeq.Play();
                    break;

                case Key.D5:
                    this.Language = System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN");
                    break;

                case Key.D6:
                    Trace.WriteLine($"SampleRate:{_modbusSynchronizer.SampleRate}");
                    break;
            }
        }

        //VideoFrameSequence vfSeq;

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            //vfSeq = new  VideoFrameSequence();
            //vfSeq.Open(new Uri(_videoPath));
            //Image_View.Source = vfSeq.Source;

            //_monitor = new DeviceWatcher();   // 默认 AutoDispatch
            //_monitor.DeviceChanged += (s, ev) =>
            {
                // 已在 UI 线程（通过 SynchronizationContext.Post 回到 Start 调用线程），可直接操作控件
                //Trace.WriteLine($"[{ev.Category}] {(ev.IsArrival ? "接入" : "移除")} {ev.DeviceName} {ev.DevicePath}\r\n");
            };
            //_monitor.Start();

            //var factory = new ModbusFactory();
            //_master = factory.CreateRtuMaster("CH A", 38400);
            //_modbusSynchronizer = new ModbusSynchronizer(_master, null);
            //_modbusSynchronizer.CoilInputsValueChanged += ModbusSynchronizer_CoilInputsValueChanged;
            //for (ushort address = 0; address < 8; address++)
            {
                //_modbusSynchronizer.AddRegister(new RegisterPoint(0x01, RegisterType.CoilInputs, address, 1, address));
            }
            //_modbusSynchronizer.StartSync();
            //Task.Run(SyncLoop, CancellationToken.None);

            //_serialPort = new SerialPort(SerialPortExtensions.GetPortName("CH A"), 38400);
            //_serialPort.AutoReconnection();
            //_serialPort.Open();
        }
        
        private void ModbusSynchronizer_CoilInputsValueChanged(object sender, RegisterPointChangedEventArgs<bool> e)
        {
            Trace.WriteLine($"Coil Inputs Changed:{e.RegisterPoint} {string.Join(",", e.NewValue)}");
        }

        private void Local_Changed(object sender, DeviceListChangedEventArgs e)
        {
            Trace.WriteLine($"Device Changed: {e}");
            var devices = DeviceList.Local.GetSerialDevices();
            foreach(var device in devices)
            {
                Trace.WriteLine($"Device Changed: {device.DevicePath} {device.GetSerialNumber()}");
            }
        }

        private void ImageSeq_RenderChanged(object sender, EventArgs e)
        {
            var imageSeq = sender as ImageSequence;
            Trace.WriteLine($"RenderChanged: {imageSeq.FrameIndex}/{imageSeq.FrameCount}");

            //if (imageSeq.FrameIndex == 20) imageSeq.Pause();
        }
    }
}
