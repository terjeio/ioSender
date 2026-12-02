/*
 * JobControl.xaml.cs - part of CNC Controls library for Grbl
 *
 * v0.47 / 2026-02-22 / Io Engineering (Terje Io)
 *
 */

/*

Copyright (c) 2018-2026, Io Engineering (Terje Io)
All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

· Redistributions of source code must retain the above copyright notice, this
list of conditions and the following disclaimer.

· Redistributions in binary form must reproduce the above copyright notice, this
list of conditions and the following disclaimer in the documentation and/or
other materials provided with the distribution.

· Neither the name of the copyright holder nor the names of its contributors may
be used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

*/

using System;
using System.ComponentModel;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Threading;
using CNC.Core;
using CNC.GCode;

namespace CNC.Controls
{
    public partial class JobControl : UserControl
    {
        private enum StreamingHandler
        {
            Idle = 0,
            SendFile,
            FeedHold,
            ToolChange,
            AwaitAction,
            AwaitIdle,
            Previous,
            Max // only used for array instantiation
        }

        private struct StreamingHandlerFn
        {
            public StreamingHandler Handler;
            public bool Count;
            public Func<StreamingState, bool, bool> Call;
        }

        private struct JobData
        {
            public int CurrBlock, LastExecuting, PendingLine, PgmEndLine, ToolChangeLine, ACKPending, serialUsed;
            public bool Started, Transferred, Complete, IsSDFile, IsChecking, HasError, Stopped, ToolChanged;
            public GCodeBlock CurrentRow, NextRow;
        }

        private static bool keyboardMappingsOk = false;

        private int serialSize = 128;
        private bool initOK = false, isActive = false, useBuffering = false, feedHoldEnable = false;
        private volatile StreamingState streamingState = StreamingState.NoFile;
        private GrblState grblState;
        private GrblViewModel model;
        private JobData job;
        private int missed = 0;

        private StreamingHandlerFn[] streamingHandlers = new StreamingHandlerFn[(int)StreamingHandler.Max];
        private StreamingHandlerFn streamingHandler;

        //       private delegate void GcodeCallback(string data);

        public delegate void StreamingStateChangedHandler(StreamingState state, bool MPGMode);
        public event StreamingStateChangedHandler StreamingStateChanged;

        public JobControl()
        {
            InitializeComponent();

            DataContextChanged += JobControl_DataContextChanged;

            grblState.State = GrblStates.Unknown;
            grblState.Substate = 0;
            grblState.MPG = false;

            job.PgmEndLine = -1;

            streamingHandlers[(int)StreamingHandler.Idle].Call = StreamingIdle;
            streamingHandlers[(int)StreamingHandler.Idle].Count = false;

            streamingHandlers[(int)StreamingHandler.SendFile].Call = StreamingSendFile;
            streamingHandlers[(int)StreamingHandler.SendFile].Count = true;

            streamingHandlers[(int)StreamingHandler.ToolChange].Call = StreamingToolChange;
            streamingHandlers[(int)StreamingHandler.ToolChange].Count = false;

            streamingHandlers[(int)StreamingHandler.FeedHold].Call = StreamingFeedHold;
            streamingHandlers[(int)StreamingHandler.FeedHold].Count = true;

            streamingHandlers[(int)StreamingHandler.AwaitAction].Call = StreamingAwaitAction;
            streamingHandlers[(int)StreamingHandler.AwaitAction].Count = true;

            streamingHandlers[(int)StreamingHandler.AwaitIdle].Call = StreamingAwaitIdle;
            streamingHandlers[(int)StreamingHandler.AwaitIdle].Count = false;

            streamingHandler = streamingHandlers[(int)StreamingHandler.Previous] = streamingHandlers[(int)StreamingHandler.Idle];

            for (int i = 0; i < streamingHandlers.Length; i++)
                streamingHandlers[i].Handler = (StreamingHandler)i;

//            Thread.Sleep(100);

            Loaded += JobControl_Loaded;
        }

        public static readonly DependencyProperty IsCycleStartEnabledProperty = DependencyProperty.Register(nameof(IsCycleStartEnabled), typeof(bool), typeof(JobControl));
        public bool IsCycleStartEnabled
        {
            get { return (bool)GetValue(IsCycleStartEnabledProperty); }
            set { SetValue(IsCycleStartEnabledProperty, value); }
        }

        public static readonly DependencyProperty IsFeedHoldEnabledProperty = DependencyProperty.Register(nameof(IsFeedHoldEnabled), typeof(bool), typeof(JobControl));
        public bool IsFeedHoldEnabled
        {
            get { return (bool)GetValue(IsFeedHoldEnabledProperty); }
            set { SetValue(IsFeedHoldEnabledProperty, value); }
        }

        public static readonly DependencyProperty IsStopEnabledEnabledProperty = DependencyProperty.Register(nameof(IsStopEnabled), typeof(bool), typeof(JobControl));
        public bool IsStopEnabled
        {
            get { return (bool)GetValue(IsStopEnabledEnabledProperty); }
            set { SetValue(IsStopEnabledEnabledProperty, value); }
        }

        public static readonly DependencyProperty IsRewindEnabledProperty = DependencyProperty.Register(nameof(IsRewindEnabled), typeof(bool), typeof(JobControl));
        public bool IsRewindEnabled
        {
            get { return (bool)GetValue(IsRewindEnabledProperty); }
            set { SetValue(IsRewindEnabledProperty, value); }
        }

        private void JobControl_Loaded(object sender, RoutedEventArgs e)
        {
            if (!System.ComponentModel.DesignerProperties.GetIsInDesignMode(this))
            {
                AppConfig.Settings.Base.PropertyChanged += Base_PropertyChanged;

                if (!keyboardMappingsOk && DataContext is GrblViewModel)
                {
                    KeypressHandler keyboard = (DataContext as GrblViewModel).Keyboard;

                    keyboardMappingsOk = true;

                    var parent = UIUtils.TryFindParent<UserControl>(this);

                    keyboard.AddHandler(Key.R, ModifierKeys.Alt, StartJob, parent);
                    keyboard.AddHandler(Key.S, ModifierKeys.Alt, StopJob, parent);
                    keyboard.AddHandler(Key.H, ModifierKeys.Control, Home, parent);
                    keyboard.AddHandler(Key.U, ModifierKeys.Control, Unlock);
                    keyboard.AddHandler(Key.R, ModifierKeys.Shift | ModifierKeys.Control, Reset);
                    keyboard.AddHandler(Key.Space, ModifierKeys.None, FeedHold, parent);
                    keyboard.AddHandler(Key.F1, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F2, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F3, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F4, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F5, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F6, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F7, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F8, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F9, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F10, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F11, ModifierKeys.None, FnKeyHandler);
                    keyboard.AddHandler(Key.F12, ModifierKeys.None, FnKeyHandler);

                    keyboard.AddHandler(Key.OemMinus, ModifierKeys.Control, FeedRateDown);
                    keyboard.AddHandler(Key.OemPlus, ModifierKeys.Control, FeedRateUp);
                    keyboard.AddHandler(Key.OemMinus, ModifierKeys.Shift | ModifierKeys.Control, FeedRateDownFine);
                    keyboard.AddHandler(Key.OemPlus, ModifierKeys.Shift | ModifierKeys.Control, FeedRateUpFine);
                }

                GCodeParser.IgnoreM6 = AppConfig.Settings.Base.IgnoreM6;
                GCodeParser.IgnoreM7 = AppConfig.Settings.Base.IgnoreM7;
                GCodeParser.IgnoreM8 = AppConfig.Settings.Base.IgnoreM8;

                useBuffering = AppConfig.Settings.Base.UseBuffering; // && GrblInfo.IsGrblHAL;
            }
        }

        private void Base_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            GCodeParser.IgnoreM6 = AppConfig.Settings.Base.IgnoreM6;
            GCodeParser.IgnoreM7 = AppConfig.Settings.Base.IgnoreM7;
            GCodeParser.IgnoreM8 = AppConfig.Settings.Base.IgnoreM8;
            GCodeParser.IgnoreG61G64 = AppConfig.Settings.Base.IgnoreG61G64;

            useBuffering = AppConfig.Settings.Base.UseBuffering; // && GrblInfo.IsGrblHAL;
        }

        private void JobControl_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.OldValue != null && e.OldValue is INotifyPropertyChanged)
                ((INotifyPropertyChanged)e.OldValue).PropertyChanged -= OnDataContextPropertyChanged;
            if (e.NewValue != null && e.NewValue is INotifyPropertyChanged)
            {
                model = (GrblViewModel)e.NewValue;
                model.PropertyChanged += OnDataContextPropertyChanged;
                model.OnRealtimeStatusProcessed += RealtimeStatusProcessed;
                model.OnCommandResponseReceived += ResponseReceived;
                model.OnCycleStart += OnCycleStart;
                model.OnStop += OnStop;
                GCode.File.Model = model;
            }
        }

        private void OnStop(object sender, EventArgs e)
        {
            JobTimer.Stop();
            job.Stopped = true;
            streamingHandler.Call(StreamingState.Stop, true);
        }

        private void OnCycleStart(object sender, EventArgs e)
        {
            if (isActive && JobPending)
            {
                CycleStart(0);
            }
        }

        private void RealtimeStatusProcessed(string response)
        {
            if (JobTimer.IsRunning && !JobTimer.IsPaused)
                model.RunTime = JobTimer.RunTime;
        }

        private void OnDataContextPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (sender is GrblViewModel) switch (e.PropertyName)
            {
                case nameof(GrblViewModel.LineNumber):
                    if(job.CurrBlock > 0)
                    {
                        int found = 0;
                        var block = job.CurrBlock;
                        var lineNum = (sender as GrblViewModel).LineNumber;
                        do
                        {
                            if(GCode.File.Data[block].LineNum == lineNum)
                            {
                                found = block - 1;
                                GCode.File.Data[block].Sent = "@";
                                model.ScrollPosition = block > 5 ? block - 5 : 0;
                                break;
                            }
                        } while (--block >= job.LastExecuting);

                        while (job.LastExecuting < found)
                        {
                            GCode.File.Data[++job.LastExecuting].Sent = "ok";
                        }
                    }
                    break;

                case nameof(GrblViewModel.GrblState):
                    GrblStateChanged((sender as GrblViewModel).GrblState);
                    break;

                case nameof(GrblViewModel.MDI):
                    SendCommand((sender as GrblViewModel).MDI);
                    break;

                case nameof(GrblViewModel.StartFromBlockNum):
                    CycleStart((sender as GrblViewModel).StartFromBlockNum);
                    break;

                    case nameof(GrblViewModel.IsMPGActive):
                    grblState.MPG = (sender as GrblViewModel).IsMPGActive == true;
                    (sender as GrblViewModel).Poller.SetState(grblState.MPG ? 0 : AppConfig.Settings.Base.PollInterval);
                    streamingHandler.Call(grblState.MPG ? StreamingState.Disabled : StreamingState.Idle, false);
                    break;

                case nameof(GrblViewModel.ProgramEnd):
                    if (!GCode.File.IsLoaded)
                        streamingHandler.Call(model.IsSDCardJob ? StreamingState.JobFinished : StreamingState.NoFile, model.IsSDCardJob);
                    else if(JobTimer.IsRunning && !job.Complete)
                        streamingHandler.Call(StreamingState.JobFinished, true);
                    if (!model.IsParserStateLive)
                        SendCommand(GrblConstants.CMD_GETPARSERSTATE);
                    break;

                case nameof(GrblViewModel.FileName):
                {
                    job.IsSDFile = false;
                    if(string.IsNullOrEmpty((sender as GrblViewModel).FileName))
                        job.NextRow = null;
                    else
                    {
                        job.ToolChangeLine = -1;
                        job.ToolChanged = false;
                        job.CurrBlock = job.PendingLine = job.ACKPending = model.BlockExecuting = 0;
                        job.PgmEndLine = GCode.File.Blocks - 1;
                        if ((sender as GrblViewModel).IsPhysicalFileLoaded)
                        {
                            if (GCode.File.ToolChanges > 0)
                            {
                                if (!GrblSettings.HasSetting(grblHALSetting.ToolChangeMode))
                                    MessageBox.Show(string.Format((string)FindResource("JobToolChanges"), GCode.File.ToolChanges), "ioSender", MessageBoxButton.OK, MessageBoxImage.Warning);
                                else if (GrblSettings.GetInteger(grblHALSetting.ToolChangeMode) > 0 && !model.IsTloReferenceSet)
                                    MessageBox.Show(string.Format((string)FindResource("JobToolReference"), GCode.File.ToolChanges), "ioSender", MessageBoxButton.OK, MessageBoxImage.Warning);
                            }
                            if (GCode.File.HasGoPredefinedPosition && (sender as GrblViewModel).IsGrblHAL && (sender as GrblViewModel).HomedState != HomedState.Homed)
                                MessageBox.Show((string)FindResource("JobG28G30"), "ioSender", MessageBoxButton.OK, MessageBoxImage.Warning);
                            streamingHandler.Call(GCode.File.IsLoaded ? StreamingState.Idle : StreamingState.NoFile, false);
                        }
                    }
                    break;
                }

                case nameof(GrblViewModel.FeedHoldDisabled):
                    IsFeedHoldEnabled = !(sender as GrblViewModel).FeedHoldDisabled && feedHoldEnable;
                    break;

                case nameof(GrblViewModel.GrblReset):
                    JobTimer.Stop();
                    streamingHandler.Call(StreamingState.Stop, true);
                    break;
            }
        }

        public bool canJog { get { return grblState.State == GrblStates.Idle || grblState.State == GrblStates.Tool || grblState.State == GrblStates.Jog; } }
        public bool JobPending { get { return GCode.File.IsLoaded && !JobTimer.IsRunning; } }

        public bool Activate(bool activate)
        {
            if (activate && !initOK)
            {
                initOK = true;
                serialSize = Math.Min(AppConfig.Settings.Base.MaxBufferSize, (int)(GrblInfo.SerialBufferSize * 0.9f)); // size should be less than hardware handshake HWM
                GCode.File.Parser.Dialect = GrblInfo.IsGrblHAL ? Dialect.GrblHAL : Dialect.Grbl;
                GCode.File.Parser.ExpressionsSupported = GrblInfo.ExpressionsSupported;

                if (GrblInfo.HasRTC)
                    SendCommand("$RTC=" + DateTime.Now.ToLocalTime().ToString("s"));
            }

            EnablePolling(activate);

            isActive = activate;

            return isActive;
        }

        public void EnablePolling(bool enable)
        {
            if (enable)
                model.Poller.SetState(AppConfig.Settings.Base.PollInterval);
            else if (model.Poller.IsEnabled && model.GrblState.State != GrblStates.Home)
                model.Poller.SetState(0);
        }

        #region Keyboard shortcut handlers

        private bool FeedRateUpFine(Key key)
        {
            Comms.com.WriteByte((byte)GrblConstants.CMD_FEED_OVR_FINE_PLUS);
            return true;
        }

        private bool FeedRateDownFine(Key key)
        {
            Comms.com.WriteByte((byte)GrblConstants.CMD_FEED_OVR_FINE_MINUS);
            return true;
        }

        private bool FeedRateUp(Key key)
        {
            Comms.com.WriteByte((byte)GrblConstants.CMD_FEED_OVR_COARSE_PLUS);
            return true;
        }

        private bool FeedRateDown(Key key)
        {
            Comms.com.WriteByte((byte)GrblConstants.CMD_FEED_OVR_COARSE_MINUS);
            return true;
        }

        private bool StopJob(Key key)
        {
            streamingHandler.Call(StreamingState.Stop, false);
            return true;
        }

        private bool StartJob(Key key)
        {
            CycleStart(0);
            return true;
        }

        private bool Home(Key key)
        {
            model.ExecuteCommand(GrblConstants.CMD_HOMING);
            return true;
        }

        private bool Unlock(Key key)
        {
            model.ExecuteCommand(GrblConstants.CMD_UNLOCK);
            return true;
        }

        private bool Reset(Key key)
        {
            Comms.com.WriteByte((byte)GrblConstants.CMD_RESET);
            return true;
        }

        private bool FeedHold(Key key)
        {
            if (grblState.State != GrblStates.Idle)
                btnHold_Click(null, null);
            return grblState.State != GrblStates.Idle;
        }

        private bool FnKeyHandler(Key key)
        {
            if(!model.IsJobRunning)
            {
                int id = int.Parse(key.ToString().Substring(1));
                var macro = AppConfig.Settings.Macros.FirstOrDefault(o => o.Id == id);
                if (macro != null && (!macro.ConfirmOnExecute || MessageBox.Show(string.Format("Run {0} macro?", macro.Name), "Run macro", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes))
                {
                    if(!Grbl.SendRealtimeCommand(macro.Code))
                        model.ExecuteCommand(macro.Code);
                    return true;
                }
            }
            return false;
        }

        #endregion

        public bool CallHandler (StreamingState state, bool always)
        {
            return streamingHandler.Call(state, always);
        }

        #region UIevents

        void btnRewind_Click(object sender, RoutedEventArgs e)
        {
            RewindFile();
            streamingHandler.Call(streamingState, true);
        }

        void btnHold_Click(object sender, RoutedEventArgs e)
        {
            Comms.com.WriteByte(GrblLegacy.ConvertRTCommand(GrblConstants.CMD_FEED_HOLD));
        }

        void btnStop_Click(object sender, RoutedEventArgs e)
        {
            streamingHandler.Call(StreamingState.Stop, true);
        }

        void btnStart_Click(object sender, RoutedEventArgs e)
        {
            CycleStart(0);
        }

        #endregion

        public void CycleStart(int fromBlock)
        {
            if (grblState.State == GrblStates.Hold || (grblState.State == GrblStates.Run && grblState.Substate == 1) || (grblState.State == GrblStates.Door && (grblState.Substate == 0 || grblState.Substate == 5)))
                Comms.com.WriteByte(GrblLegacy.ConvertRTCommand(GrblConstants.CMD_CYCLE_START));
            else if(grblState.State == GrblStates.Idle && model.SDRewind) {
                streamingHandler.Call(StreamingState.Start, false);
                Comms.com.WriteByte(GrblLegacy.ConvertRTCommand(GrblConstants.CMD_CYCLE_START));
            }
            else if (grblState.State == GrblStates.Tool)
            {
                model.Message = string.Empty;
                job.ToolChanged = false;
                job.ToolChangeLine = -1;
                Comms.com.WriteByte(GrblLegacy.ConvertRTCommand(GrblConstants.CMD_CYCLE_START));
            }
            else if(JobTimer.IsRunning)
            {
                JobTimer.Pause = false;
                streamingHandler.Call(StreamingState.Send, false);
            }
            else if (GCode.File.IsLoaded)
            {
                model.Message = model.RunTime = string.Empty;
                if(job.ToolChanged)
                {
                    job.ToolChanged = false;
                    if (job.ToolChangeLine != -1)
                    {
                        job.ToolChangeLine = -1;
                        SendNextLine();
                    }
                }
                else if (model.IsSDCardJob)
                {
                    Comms.com.WriteCommand(GrblConstants.CMD_SDCARD_RUN + model.FileName.Substring(7));
                }
                else
                {
                    job.ToolChangeLine = -1;
                    model.BlockExecuting = fromBlock;
                    job.CurrBlock = job.ACKPending = job.PendingLine = fromBlock;
                    job.serialUsed = missed = 0;
                    job.Started = job.Transferred = job.HasError = job.ToolChanged = false;
                    job.NextRow = GCode.File.Data[job.CurrBlock];
                    Comms.com.PurgeQueue();
                    JobTimer.Start();
                    streamingHandler.Call(StreamingState.Send, false);
                    if ((job.IsChecking = model.GrblState.State == GrblStates.Check))
                        model.Message = (string)FindResource("Checking");

                    bool? res = null;
                    CancellationToken cancellationToken = new CancellationToken();

                    // Wait a bit for unlikely event before starting...
                    new Thread(() =>
                    {
                        res = WaitFor.SingleEvent<string>(
                        cancellationToken,
                        null,
                        a => model.OnGrblReset += a,
                        a => model.OnGrblReset -= a,
                       250);
                    }).Start();

                    while (res == null)
                        EventUtils.DoEvents();

                    SendNextLine();
                }
            }
        }

        public void SendRTCommand(string command)
        {
            var b = Convert.ToInt32(command[0]);

            if(b > 255) switch(b)
            { 
                case 8222:
                    b = GrblConstants.CMD_SAFETY_DOOR;
                    break;

                case 8225:
                    b = GrblConstants.CMD_STATUS_REPORT_ALL;
                    break;

                case 710:
                    b = GrblConstants.CMD_OPTIONAL_STOP_TOGGLE;
                    break;

                case 8240:
                    b = GrblConstants.CMD_SINGLE_BLOCK_TOGGLE;
                    break;
            }

            if(b <= 255)
                Comms.com.WriteByte((byte)b);
        }

        private void SendCommand(string command)
        {
            if (command.Length == 1)
                SendRTCommand(command);
            else if (streamingState == StreamingState.Idle ||
                      streamingState == StreamingState.NoFile ||
                       streamingState == StreamingState.JobFinished ||
                        streamingState == StreamingState.ToolChange ||
                         streamingState == StreamingState.Stop ||
                          (command == GrblConstants.CMD_UNLOCK && streamingState != StreamingState.Send))
            {
                //                command = command.ToUpper();
                try
                {
                    string c = command;
                    GCode.File.Parser.ParseBlock(ref c, true);
                    GCode.File.Commands.Enqueue(command);
                    if (streamingState != StreamingState.SendMDI)
                    {
                        streamingState = StreamingState.SendMDI;
                        ResponseReceived("go");
                    }
                }
                catch
                {
                }
            }
        }

        public void RewindFile()
        {
            job.Complete = false;

            if (GCode.File.IsLoaded)
            {
                using (new UIUtils.WaitCursor())
                {
                    IsCycleStartEnabled = false;

   //                 grdGCode.DataContext = null;

                    GCode.File.ClearStatus();

                    //                  grdGCode.DataContext = GCode.File.Data.DefaultView;
                    model.ScrollPosition = 0;
                    job.ToolChangeLine = -1;
                    job.CurrBlock = job.LastExecuting = job.PendingLine = job.ACKPending = model.BlockExecuting = 0;
                    job.PgmEndLine = GCode.File.Blocks - 1;

                    IsCycleStartEnabled = true;
                }
            }
        }

        private void SetStreamingHandler(StreamingHandler handler)
        {
            if (handler == StreamingHandler.Previous)
                streamingHandler = streamingHandlers[(int)StreamingHandler.Previous];
            else if (streamingHandler.Handler != handler)
            {
                if (handler == StreamingHandler.Idle)
                    streamingHandler = streamingHandlers[(int)StreamingHandler.Previous] = streamingHandlers[(int)StreamingHandler.Idle];
                else {
                    streamingHandlers[(int)StreamingHandler.Previous] = streamingHandler;
                    streamingHandler = streamingHandlers[(int)handler];
                    if (handler == StreamingHandler.AwaitAction)
                        streamingHandler.Count = true;
                }
            }
        }

        public bool StreamingToolChange(StreamingState newState, bool always)
        {
            bool changed = streamingState != newState;

            switch (newState)
            {
                case StreamingState.ToolChange:
                    model.IsJobRunning = false; // only enable UI if no ATC?
                    IsCycleStartEnabled = true;
                    IsFeedHoldEnabled = (feedHoldEnable = false);
                    IsStopEnabled = true;
                    if (JobTimer.IsRunning)
                        JobTimer.Pause = true;
                    break;

                case StreamingState.Idle:
                case StreamingState.Send:
                    if (JobTimer.IsRunning)
                    {
                        model.IsJobRunning = true;
                        JobTimer.Pause = false;
                        if (job.ToolChangeLine >= 0)
                            GCode.File.Data[job.ToolChangeLine].Sent = "ok";
                        SetStreamingHandler(StreamingHandler.SendFile);
                    }
                    else
                        SetStreamingHandler(StreamingHandler.Previous);
                    job.ToolChanged = true;
                    break;

                case StreamingState.Error:
                    SetStreamingHandler(StreamingHandler.Previous);
                    break;

                case StreamingState.Stop:
                    SetStreamingHandler(StreamingHandler.Idle);
                    break;
            }

            if (streamingHandler.Handler != StreamingHandler.ToolChange)
                return streamingHandler.Call(newState, true);
            else if (changed)
            {
                model.StreamingState = streamingState = newState;
                StreamingStateChanged?.Invoke(streamingState, grblState.MPG);
            }

            return true;
        }

        public bool StreamingFeedHold(StreamingState newState, bool always)
        {
            bool changed = streamingState != newState;

            if (always || changed)
            {
                switch (newState)
                {
                    case StreamingState.Halted:
                    case StreamingState.FeedHold:
                        IsCycleStartEnabled = true;
                        IsFeedHoldEnabled = (feedHoldEnable = false);
                        if ((IsStopEnabled = model.IsJobRunning || model.IsSDCardJob) && !GrblInfo.IsGrblHAL)
                            btnStop.Content = (string)FindResource("JobStop");
                        streamingHandler.Count = job.CurrentRow != null;
                        break;

                    case StreamingState.Send:
                    case StreamingState.Error:
                    case StreamingState.Idle:
                        SetStreamingHandler(StreamingHandler.Previous);
                        break;

                    case StreamingState.Stop:
                        SetStreamingHandler(StreamingHandler.Idle);
                        break;

                    case StreamingState.JobFinished:
                        SetStreamingHandler(StreamingHandler.SendFile);
                        break;
                }
            }

            if (streamingHandler.Handler != StreamingHandler.FeedHold)
                return streamingHandler.Call(newState, true);
            else if (changed)
            {
                model.StreamingState = streamingState = newState;
                StreamingStateChanged?.Invoke(streamingState, grblState.MPG);
            }

            return true;
        }

        public bool StreamingSendFile(StreamingState newState, bool always)
        {
            bool changed = streamingState != newState;

            if (changed || always)
            {
                switch (newState)
                {
                    case StreamingState.Idle:
                        if(streamingState == StreamingState.Error)
                        {
                            IsCycleStartEnabled = !GrblInfo.IsGrblHAL; // BAD! ?
                            IsFeedHoldEnabled = (feedHoldEnable = false);
                            IsStopEnabled = true;
                            SetStreamingHandler(StreamingHandler.AwaitAction);
                        }
                        else
                            changed = false; // ignore
                        break;

                    case StreamingState.Send:
                        if (!model.IsJobRunning)
                            model.IsJobRunning = true;
                        IsCycleStartEnabled = false;
                        IsFeedHoldEnabled = (feedHoldEnable = true) && !model.FeedHoldDisabled;
                        IsStopEnabled = true;
                        IsRewindEnabled = false;
                        break;

                    case StreamingState.Error:
                    case StreamingState.Halted:
                        IsFeedHoldEnabled = (feedHoldEnable = false);
                        break;

                    case StreamingState.FeedHold:
                        SetStreamingHandler(StreamingHandler.FeedHold);
                        break;

                    case StreamingState.ToolChange:
                        SetStreamingHandler(StreamingHandler.ToolChange);
                        break;

                    case StreamingState.JobFinished:
                        if (grblState.State == GrblStates.Idle || grblState.State == GrblStates.Check)
                            newState = StreamingState.Idle;
                        job.Complete = job.Transferred = true;
                        job.ACKPending = 0;
                        // Keep job.CurrBlock referencing the last block (instead of 0) so that
                        // the Ln: driven current line indicator (OnDataContextPropertyChanged) keeps
                        // updating while the controller physically finishes executing the buffered
                        // lines. It is properly reset by RewindFile() once the controller reports it
                        // is actually idle.
                        job.CurrBlock = job.PgmEndLine;
                        job.CurrentRow = job.NextRow = null;
                        model.BlockExecuting = 0;
                        SetStreamingHandler(StreamingHandler.AwaitIdle);
                        break;

                    case StreamingState.Stop:
                        if (GrblInfo.IsGrblHAL)
                            SetStreamingHandler(StreamingHandler.Idle);
                        else
                        {
                            newState = StreamingState.Paused;
                            SetStreamingHandler(StreamingHandler.AwaitAction);
                        }
                        break;
                }
            }

            if (streamingHandler.Handler != StreamingHandler.SendFile)
                return streamingHandler.Call(newState, true);
            else if (changed)
            {
                model.StreamingState = streamingState = newState;
                StreamingStateChanged?.Invoke(streamingState, grblState.MPG);
            }

            return true;
        }

        public bool StreamingAwaitAction(StreamingState newState, bool always)
        {
            bool changed = streamingState != newState || newState == StreamingState.Idle;

            if (changed || always)
            {
                switch (newState)
                {
                    case StreamingState.Idle:
                        IsCycleStartEnabled = !GrblInfo.IsGrblHAL;
                        break;

                    case StreamingState.Stop:
                        if (GrblInfo.IsGrblHAL) {
                            if (!model.GrblReset)
                            {
                                Comms.com.WriteByte(GrblConstants.CMD_STOP);
                                if (!model.IsParserStateLive)
                                    SendCommand(GrblConstants.CMD_GETPARSERSTATE);
                            }
                        } else if(grblState.State == GrblStates.Run)
                            Comms.com.WriteByte(GrblConstants.CMD_RESET);
                        newState = StreamingState.Idle;
                        SetStreamingHandler(StreamingHandler.AwaitIdle);
                        break;

                    // Note: Only entered in legacy mode
                    case StreamingState.Paused:
                        IsCycleStartEnabled = false;
                        IsFeedHoldEnabled = (feedHoldEnable = false);
                        IsCycleStartEnabled = true;
                        IsStopEnabled = true;
                        btnStop.Content = (string)FindResource("JobStop");
                        if (job.ACKPending == 0)
                            streamingHandler.Count = false;
                        break;

                    case StreamingState.Send:
                        SetStreamingHandler(StreamingHandler.SendFile);
                        SendNextLine();
                        break;

                    case StreamingState.JobFinished:
                        SetStreamingHandler(StreamingHandler.SendFile);
                        break;
                }
            }

            if (streamingHandler.Handler != StreamingHandler.AwaitAction)
                return streamingHandler.Call(newState, true);
            else if (changed)
            {
                model.StreamingState = streamingState = newState;
                StreamingStateChanged?.Invoke(streamingState, grblState.MPG);
            }

            return true;
        }

        public bool StreamingAwaitIdle(StreamingState newState, bool always)
        {
            bool changed = streamingState != newState || newState == StreamingState.Idle;

            if (changed || always)
            {
                switch (newState)
                {
                    case StreamingState.Idle:
                        model.RunTime = JobTimer.RunTime;
                        JobTimer.Stop();
                        RewindFile();
                        SetStreamingHandler(StreamingHandler.Idle);
                        break;

                    case StreamingState.Error:
                    case StreamingState.Halted:
                        IsCycleStartEnabled = !GrblInfo.IsGrblHAL;
                        IsFeedHoldEnabled = (feedHoldEnable = false);
                        IsStopEnabled = true;
                        break;

                    case StreamingState.Send:
                        IsCycleStartEnabled = false;
                        IsFeedHoldEnabled = (feedHoldEnable = true) && !model.FeedHoldDisabled;
                        IsStopEnabled = true;
                        IsRewindEnabled = false;
                        break;

                    case StreamingState.FeedHold:
                        SetStreamingHandler(StreamingHandler.FeedHold);
                        break;

                    case StreamingState.Stop:
                        SetStreamingHandler(StreamingHandler.Idle);
                        break;
                }
            }

            if (streamingHandler.Handler != StreamingHandler.AwaitIdle)
                return streamingHandler.Call(newState, true);
            else if (changed)
            {
                model.StreamingState = streamingState = newState;
                StreamingStateChanged?.Invoke(streamingState, grblState.MPG);
            }

            return true;
        }

        public bool StreamingIdle(StreamingState newState, bool always)
        {
            bool changed = streamingState != newState || newState == StreamingState.Idle;

            if (changed || always)
            {
                switch (newState)
                {
                    case StreamingState.Disabled:
                        IsEnabled = false;
                        break;

                    case StreamingState.JobFinished:
                        if(model.IsSDCardJob && grblState.State == GrblStates.Check)
                            SetStreamingHandler(StreamingHandler.SendFile);
                        break;

                    case StreamingState.Idle:
                    case StreamingState.NoFile:
                        IsEnabled = !grblState.MPG;
                        IsCycleStartEnabled = GCode.File.IsLoaded || (model.IsSDCardJob && model.SDRewind);
                        IsStopEnabled = model.IsSDCardJob && model.SDRewind;
                        IsFeedHoldEnabled = (feedHoldEnable = !grblState.MPG) && !model.FeedHoldDisabled;
                        IsRewindEnabled = !grblState.MPG && GCode.File.IsLoaded && job.CurrBlock != 0;
                        model.IsJobRunning = JobTimer.IsRunning;
                        break;

                    case StreamingState.Send:
                        if (!string.IsNullOrEmpty(model.FileName) && !grblState.MPG)
                            model.IsJobRunning = true;
                        if (JobTimer.IsRunning)
                            SetStreamingHandler(StreamingHandler.SendFile);
                        else
                        {
                            IsStopEnabled = true;
                            IsFeedHoldEnabled = (feedHoldEnable = !grblState.MPG) && !model.FeedHoldDisabled;
                        }
                        break;

                    case StreamingState.Start: // Streaming from SD Card
                        job.IsSDFile = true;
                        break;

                    case StreamingState.Error:
                    case StreamingState.Halted:
                        IsCycleStartEnabled = !grblState.MPG;
                        IsFeedHoldEnabled = (feedHoldEnable = false);
                        IsStopEnabled = !grblState.MPG;
                        break;

                    case StreamingState.FeedHold:
                        SetStreamingHandler(StreamingHandler.FeedHold);
                        break;

                    case StreamingState.ToolChange:
                        SetStreamingHandler(StreamingHandler.ToolChange);
                        break;

                    case StreamingState.Stop:
                        IsFeedHoldEnabled = (feedHoldEnable = !(grblState.MPG || grblState.State == GrblStates.Alarm)) && !model.FeedHoldDisabled;
                        IsCycleStartEnabled = feedHoldEnable && GCode.File.IsLoaded; //!GrblInfo.IsGrblHAL;
                        IsStopEnabled = false;
                        IsRewindEnabled = false;
                        model.IsJobRunning = false;
                        job.CurrentRow = job.NextRow = null;
                        if (model.IsSDCardJob && !GCode.File.IsLoaded)
                            model.FileName = string.Empty;
                        if (!grblState.MPG && !job.Stopped)
                        {
                            if (GrblInfo.IsGrblHAL && !(grblState.State == GrblStates.Home || grblState.State == GrblStates.Alarm))
                            {
                                if (!model.GrblReset)
                                {
                                    Comms.com.WriteByte(GrblConstants.CMD_STOP);
                                    if (!model.IsParserStateLive)
                                        SendCommand(GrblConstants.CMD_GETPARSERSTATE);
                                }
                            }
                            else if (grblState.State == GrblStates.Hold && !model.GrblReset)
                                Comms.com.WriteByte(GrblConstants.CMD_RESET);
                        }
                        job.Stopped = false;
                        if (JobTimer.IsRunning)
                        {
                            always = false;
                            model.StreamingState = streamingState = streamingState == StreamingState.Error ? StreamingState.Idle : newState;
                            SetStreamingHandler(StreamingHandler.AwaitIdle);
                        } else if(grblState.State != GrblStates.Alarm)
                            return streamingHandler.Call(StreamingState.Idle, true);
                        break;
                }
            }

            if (streamingHandler.Handler != StreamingHandler.Idle)
                return streamingHandler.Call(newState, always);
            else if (changed)
            {
                model.StreamingState = streamingState = newState;
                StreamingStateChanged?.Invoke(streamingState, grblState.MPG);
            }

            return true;
        }

        void GrblStateChanged(GrblState newstate)
        {
            if (grblState.State == GrblStates.Jog)
                model.IsJobRunning = false;

            if (isActive) switch(newstate.State)
            {
                case GrblStates.Idle:
                    streamingHandler.Call(StreamingState.Idle, true);
                    break;

                case GrblStates.Jog:
                    model.IsJobRunning = !model.IsToolChanging;
                    break;

                //case GrblStates.Check
                //    streamingHandler.Call(StreamingState.Send, false);
                //    break;

                case GrblStates.Run:
                    if (JobTimer.IsPaused)
                        JobTimer.Pause = false;
                    if (model.StreamingState != StreamingState.Error)
                        streamingHandler.Call(StreamingState.Send, false);
                    if (newstate.Substate == 1)
                    {
                        IsCycleStartEnabled = !grblState.MPG;
                        IsFeedHoldEnabled = (feedHoldEnable = false);
                    }
                    else if (grblState.Substate == 1)
                    {
                        IsCycleStartEnabled = false;
                        IsFeedHoldEnabled = (feedHoldEnable = !grblState.MPG) && !model.FeedHoldDisabled;
                    }
                    if (!GrblInfo.IsGrblHAL)
                        btnStop.Content = (string)FindResource("JobPause");
                    break;

                case GrblStates.Tool:
                    if (grblState.State != GrblStates.Jog)
                    {
                        if (JobTimer.IsRunning && job.PendingLine > 0 && !model.IsSDCardJob)
                        {
                            job.ToolChangeLine = job.PendingLine - 1;
                            GCode.File.Data[job.ToolChangeLine].Sent = "pending";
                        //      ResponseReceived("pending");
                        }
                        streamingHandler.Call(StreamingState.ToolChange, true);
                        if (!grblState.MPG)
                            Comms.com.WriteByte(GrblConstants.CMD_TOOL_ACK);
                    }
                    break;

                case GrblStates.Hold:
                    streamingHandler.Call(StreamingState.FeedHold, true);
                    break;

                case GrblStates.Home:
                    EnablePolling(true);
                    break;

                case GrblStates.Door:

                    //if (newstate.Substate == 1)
                    //    Comms.com.WriteByte(GrblConstants.CMD_TOOL_ACK);
                    //else if (newstate.Substate == 5)
                    //    streamingHandler.Call(StreamingState.ToolChange, true);

                    //if (newstate.Substate != 5 && streamingState == StreamingState.Send)
                    //    streamingHandler.Call(StreamingState.FeedHold, false);
                    //else
                    //    IsCycleStartEnabled = newstate.Substate != 5;

                    if (newstate.Substate > 0)
                    {
                        if (streamingState == StreamingState.Send)
                            streamingHandler.Call(StreamingState.FeedHold, false);
                        else
                            IsCycleStartEnabled = false;
                    } else
                        IsCycleStartEnabled = true;
                    break;

                case GrblStates.Alarm:
                    grblState.State = newstate.State;
                    grblState.Substate = newstate.Substate;
                    streamingHandler.Call(StreamingState.Stop, false);
                    break;
            }

            grblState.State = newstate.State;
            grblState.Substate = newstate.Substate;
            grblState.MPG = newstate.MPG;
        }

        private void tswSingle_Click(object sender, RoutedEventArgs e)
        {
            //toggle single block on/off
            Comms.com.WriteByte((byte)GrblConstants.CMD_SINGLE_BLOCK_TOGGLE);
        }

        private void ResponseReceived(string response)
        {
            if (streamingHandler.Count)
            {
                //if(response == "pending")
                //{
                //    job.ToolChangeLine = job.PendingLine - 1;
                //    GCode.File.Data.Rows[job.ToolChangeLine]["Sent"] = response;
                //    return;
                //}

                if (job.ACKPending > 0)
                    job.ACKPending--;

                if (!job.IsSDFile)
                {
                    var row = GCode.File.Data[job.PendingLine];
                    if (job.IsChecking || row.InFlight)
                        job.serialUsed = Math.Max(0, job.serialUsed - row.Length);
                    row.InFlight = false;
                }

                //if (streamingState == StreamingState.Send || streamingState == StreamingState.Paused)
                //{
                bool isError = response.StartsWith("error");

                if (!(job.IsSDFile || job.IsChecking))
                {
                    if (!job.HasError)
                    {
                        GCode.File.Data[job.PendingLine].Sent = response;
                    }

                    if(streamingHandler.Call == StreamingAwaitAction)
                        streamingHandler.Count = false;
                }

                if (isError)
                {
                    streamingHandler.Call(StreamingState.Error, true);
                    if(job.IsChecking && !job.HasError)
                    {
                        GCode.File.Data[job.PendingLine].Sent = response;
                    }
                    job.HasError = model.IsGrblHAL;
                }
                else if (job.PgmEndLine == job.PendingLine)
                    streamingHandler.Call(StreamingState.JobFinished, true);
                else if (streamingHandler.Count && response == "ok")
                    SendNextLine();
                //}

                if (job.Transferred)
                {
                    job.Transferred = false;
                    model.BlockExecuting = 0;
                    model.Message = (string)FindResource("TransferComplete");
                }
                else if(job.PendingLine != job.PgmEndLine )
                {
                    job.PendingLine++;
                    if(!job.IsChecking || job.PendingLine % 250 == 0)
                        model.BlockExecuting = job.PendingLine;
                }
            }
            else if (response == "ok")
                missed++;

            switch (streamingState)
            {
                case StreamingState.Send:
                    if(response == "start")
                        SendNextLine();
                    break;

                case StreamingState.SendMDI:
                    if (GCode.File.Commands.Count > 0)
                        Comms.com.WriteCommand(GCode.File.Commands.Dequeue());
                    if (GCode.File.Commands.Count == 0)
                        streamingState = StreamingState.Idle;
                    break;

                case StreamingState.Reset:
                    Comms.com.WriteCommand(GrblConstants.CMD_UNLOCK);
                    streamingState = StreamingState.AwaitResetAck;
                    break;

                case StreamingState.AwaitResetAck:
                    streamingHandler.Call(GCode.File.IsLoaded ? StreamingState.Idle : StreamingState.NoFile, false);
                    break;
            }
        }

        void SendNextLine()
        {
            while (job.NextRow != null) {

                string line = (string)job.NextRow.Data; //  GCodeUtils.StripSpaces((string)currentRow["Data"]);

                // Send comment lines as empty comment
                if ((bool)job.NextRow.IsComment && !AppConfig.Settings.Base.SendComments)
                {
                    line = "()";
                    job.NextRow.Length = line.Length + 1;
                }

                if (job.serialUsed < (serialSize - (int)job.NextRow.Length))
                {

                    if (GCode.File.Commands.Count > 0)
                        Comms.com.WriteCommand(GCode.File.Commands.Dequeue());
                    else
                    {
                        job.CurrentRow = job.NextRow;
                        job.CurrentRow.InFlight = true;

                        if (!job.IsChecking)
                            job.CurrentRow.Sent = "*";

                        if (line == "%")
                        {
                            if (!(job.Started = !job.Started))
                                job.PgmEndLine = job.CurrBlock;
                        }
                        else if (job.CurrentRow.ProgramEnd)
                            job.PgmEndLine = job.CurrBlock;
                        job.NextRow = job.PgmEndLine == job.CurrBlock ? null : GCode.File.Data[++job.CurrBlock];
                        //            ParseBlock(line + "\r");

                        // Strip existing line number and add new sequence number if enabled
                        if (AppConfig.Settings.Base.AddLineNumbers)
                        {
                            line = GCodeParser.StripLineNumber(line);
                            line = $"N{job.CurrentRow.LineNum}{line}";
                            job.CurrentRow.Length = line.Length + 1;
                        }

                        job.serialUsed += (int)job.CurrentRow.Length;
                        Comms.com.WriteString(line + '\r');
                        if (job.CurrentRow.BreakAt)
                            Comms.com.WriteString("M0" + '\r');
                    }
                    job.ACKPending++;

                    if (!useBuffering)
                        break;
                }
                else
                    break;
            }
        }
    }
}
