/*
 * DROControl.xaml.cs - part of CNC Controls library
 *
 * v0.48 / 2026-07-10 / Io Engineering (Terje Io)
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
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CNC.Core;
using CNC.GCode;

namespace CNC.Controls
{
    public partial class DROControl : UserControl
    {
        private double orgpos;
        private bool hasFocus = false;
        private Brush background = null;
        private static bool keyboardMappingsOk = false;

        public string DisplayFormat { get; private set; }

        public delegate void DROEnabledChangedHandler(bool enabled);
        public event DROEnabledChangedHandler DROEnabledChanged;

        public DROControl()
        {
            InitializeComponent();

            foreach (DROBaseControl axis in UIUtils.FindLogicalChildren<DROBaseControl>(this))
            {
                axis.txtReadout.GotFocus += txtReadout_GotFocus;
                axis.txtReadout.LostFocus += txtReadout_LostFocus;
                axis.txtReadout.PreviewKeyDown += txtReadout_PreviewKeyDown;
                axis.txtReadout.PreviewKeyUp += txtReadout_PreviewKeyUp;
                axis.btnZero.Click += btnZero_Click;
            }
        }

        public new bool IsFocused { get { return hasFocus; } }
        public bool IsFocusable { get; set; }

        public void EnableFocus()
        {
            IsFocusable = true;
        }

        private void DRO_Loaded(object sender, RoutedEventArgs e)
        {
            if (System.ComponentModel.DesignerProperties.GetIsInDesignMode(this))
                return;

            if (!keyboardMappingsOk && DataContext is GrblViewModel)
            {
                KeypressHandler keyboard = (DataContext as GrblViewModel).Keyboard;

                keyboardMappingsOk = true;

                keyboard.AddHandler(Key.X, ModifierKeys.Control | ModifierKeys.Shift, ZeroX);
                keyboard.AddHandler(Key.Y, ModifierKeys.Control | ModifierKeys.Shift, ZeroY);
                keyboard.AddHandler(Key.Z, ModifierKeys.Control | ModifierKeys.Shift, ZeroZ);
                if (GrblInfo.AxisFlags.HasFlag(AxisFlags.A))
                    keyboard.AddHandler(Key.A, ModifierKeys.Control | ModifierKeys.Shift, ZeroA);
                if (GrblInfo.AxisFlags.HasFlag(AxisFlags.B))
                    keyboard.AddHandler(Key.B, ModifierKeys.Control | ModifierKeys.Shift, ZeroB);
                if (GrblInfo.AxisFlags.HasFlag(AxisFlags.C))
                    keyboard.AddHandler(Key.C, ModifierKeys.Control | ModifierKeys.Shift, ZeroC);
                if (GrblInfo.AxisFlags.HasFlag(AxisFlags.U))
                    keyboard.AddFunction(ZeroU, null);
                if (GrblInfo.AxisFlags.HasFlag(AxisFlags.V))
                    keyboard.AddFunction(ZeroV, null);
                if (GrblInfo.AxisFlags.HasFlag(AxisFlags.W))
                    keyboard.AddFunction(ZeroW, null);
                keyboard.AddHandler(Key.D0, ModifierKeys.Control | ModifierKeys.Shift, ZeroAxes);
            }

            foreach (DROBaseControl axis in UIUtils.FindLogicalChildren<DROBaseControl>(this))
                axis.Tag = GrblInfo.AxisLetterToIndex(axis.Label);
        }

        private void txtReadout_GotFocus(object sender, RoutedEventArgs e)
        {
            if (IsFocusable && !(DataContext as GrblViewModel).IsJobRunning)
            {
                (DataContext as GrblViewModel).SuspendPositionNotifications = true;

                orgpos = (DataContext as GrblViewModel).Position.Values[(int)((NumericTextBox)(sender)).Tag];

                background = (sender as NumericTextBox).Background;
                (sender as NumericTextBox).IsReadOnly = false;
                (sender as NumericTextBox).Background = Brushes.White;

                hasFocus = true;

                DROEnabledChanged?.Invoke(true);
            }
        }

        void txtReadout_LostFocus(object sender, EventArgs e)
        {
            ((NumericTextBox)(sender)).IsReadOnly = true;

            (DataContext as GrblViewModel).SuspendPositionNotifications = false;

            if (hasFocus)
            {
                (sender as NumericTextBox).Background = background;
                (DataContext as GrblViewModel).Position.Values[(int)(sender as NumericTextBox).Tag] = orgpos;
            }

            hasFocus = false;

            DROEnabledChanged?.Invoke(false);
        }

        private void txtReadout_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!hasFocus)
                e.Handled = true;
        }

        private void txtReadout_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                NumericTextBox axis = (NumericTextBox)sender;

                if (axis.Value != orgpos)
                    AxisPositionChanged(GrblInfo.AxisIndexToLetter((int)axis.Tag), axis.Value);

                axis.IsReadOnly = true;

                DROEnabledChanged?.Invoke(false);
            }
        }

        void btnZero_Click(object sender, EventArgs e)
        {
            AxisPositionChanged(GrblInfo.AxisIndexToLetter((int)(sender as Button).Tag), 0.0d);
        }

        void btnZeroAll_Click(object sender, EventArgs e)
        {
            AxisPositionChanged("ALL", 0.0d);
        }
        void btnZeroXY_Click(object sender, EventArgs e)
        {
            AxisPositionChanged("XY", 0.0d);
        }

        private bool ZeroAxes(Key key)
        {
            AxisPositionChanged("ALL", 0d);

            return true;
        }

        private bool ZeroX(Key key)
        {
            AxisPositionChanged("X", 0d);

            return true;
        }

        private bool ZeroY(Key key)
        {
            AxisPositionChanged("Y", 0d);

            return true;
        }
        private bool ZeroZ(Key key)
        {
            AxisPositionChanged("Z", 0d);

            return true;
        }
        private bool ZeroA(Key key)
        {
            AxisPositionChanged(GrblInfo.AxisIndexToLetter(3), 0d);

            return true;
        }
        private bool ZeroB(Key key)
        {
            AxisPositionChanged(GrblInfo.AxisIndexToLetter(4), 0d);

            return true;
        }
        private bool ZeroC(Key key)
        {
            AxisPositionChanged(GrblInfo.AxisIndexToLetter(5), 0d);

            return true;
        }
        private bool ZeroU(Key key)
        {
            AxisPositionChanged(GrblInfo.AxisIndexToLetter(6), 0d);

            return true;
        }
        private bool ZeroV(Key key)
        {
            AxisPositionChanged(GrblInfo.AxisIndexToLetter(7), 0d);

            return true;
        }
        private bool ZeroW(Key key)
        {
            AxisPositionChanged(GrblInfo.AxisIndexToLetter(8), 0d);

            return true;
        }

        void AxisPositionChanged(string axis, double position)
        {
            if (GrblParserState.IsMetric != (DataContext as GrblViewModel).IsMetric)
            {
                if(GrblParserState.IsMetric)
                    position *= MeasureViewModel.MM_PER_INCH;
                else
                    position /= MeasureViewModel.MM_PER_INCH;
            }

            switch (axis)
            {
                case "ALL":
                    string s = "G90G10L20P0";
                    foreach (int i in GrblInfo.AxisFlags.ToIndices())
                        s += GrblInfo.AxisIndexToLetter(i) + "{0}";
                    (DataContext as GrblViewModel).ExecuteCommand(string.Format(s, position.ToInvariantString(GrblParserState.IsMetric ? "F3" : "F4")));
                    break;

                case "XY":
                    (DataContext as GrblViewModel).ExecuteCommand(string.Format("G10L20P0X{0}Y{0}", position.ToInvariantString(GrblParserState.IsMetric ? "F3" : "F4")));
                    break;

                default:
                    (DataContext as GrblViewModel).ExecuteCommand(string.Format("G10L20P0{0}{1}", axis, position.ToInvariantString(GrblParserState.IsMetric ? "F3" : "F4")));
                    break;
            }
        }
    }
}
