// Accepted highlight-v2 metering of an already rendered HDR frame (GF-CAP-001).
// These are not Unreal defaults or a calibrated camera EV100 implementation.
internal sealed record HdrExposure(bool Applicable, float Ev, double MeterNits,
    double TargetNits, int Samples, int InvalidSamples, int SampleColumns, int SampleRows,
    double LowPercent, double HighPercent, int[] Histogram)
{
    public string Strategy => "highlight-v2";
    internal const int BinCount=256;
    internal const double MinLogNits=-12, MaxLogNits=24;
    internal const double Low=.90, High=.99;
    internal const float MinEv=-6, MaxEv=0;

    internal static HdrExposure Measure(HdrFrame frame)
    {
        const int MaxMeteringSamples = 250_000;
        const double TargetSdrWhiteFraction = .50;
        var counts=new int[BinCount];
        var logSums=new double[BinCount];
        if(!frame.Info.Hdr || frame.Info.Format!=HdrNative.DxgiFormatR16G16B16A16Float)
            return new(false,0,0,0,0,0,0,0,Low*100,High*100,counts);
        if(!float.IsFinite(frame.Info.SdrWhiteNits) || frame.Info.SdrWhiteNits<=0)
            throw UiMessage.Resource("SdrWhite").AsException(text => new InvalidDataException(text));

        // A bounded spatial grid, with centers spread across both dimensions.
        int cols=Math.Min(frame.Width,Math.Clamp((int)Math.Sqrt((double)MaxMeteringSamples*frame.Width/frame.Height),1,MaxMeteringSamples));
        int rows=Math.Min(frame.Height,Math.Max(1,MaxMeteringSamples/cols));
        int valid=0, invalid=0;
        for(int row=0;row<rows;++row) for(int col=0;col<cols;++col) {
            int x=(int)((col+.5)*frame.Width/cols), y=(int)((row+.5)*frame.Height/rows);
            var rgb=frame.Linear(x,y);
            if(!float.IsFinite(rgb.X)||!float.IsFinite(rgb.Y)||!float.IsFinite(rgb.Z)){++invalid;continue;}
            double nits=Math.Max(0,HdrFrame.Luminance(rgb)*(double)HdrFrame.ScRgbReferenceWhiteNits);
            double log=Math.Clamp(Math.Log2(Math.Max(nits,Math.Pow(2,MinLogNits))),MinLogNits,MaxLogNits);
            int bin=Math.Clamp((int)((log-MinLogNits)/(MaxLogNits-MinLogNits)*BinCount),0,BinCount-1);
            ++counts[bin]; logSums[bin]+=log; ++valid;
        }
        if(valid==0) throw UiMessage.Resource("NoExposureSamples").AsException(text => new InvalidDataException(text));

        // Meter bright surfaces rather than the composition-dependent middle tones.
        // Exclude the brightest 1% as outliers. Keep actual log sums so uniform
        // inputs are not quantized to bin centers.
        double lower=valid*Low, upper=valid*High, weighted=0, weight=0;
        int cumulative=0;
        for(int i=0;i<BinCount;++i) {
            double included=Math.Max(0,Math.Min(cumulative+counts[i],upper)-Math.Max(cumulative,lower));
            if(included>0){weighted+=included*logSums[i]/counts[i];weight+=included;}
            cumulative+=counts[i];
        }
        double meter=Math.Pow(2,weighted/weight);
        // Accepted bright-surface target for the Windows curve, not middle gray
        // or a measured SDR output white.
        // Do not brighten intentionally dark frames.
        double target=TargetSdrWhiteFraction*frame.Info.SdrWhiteNits;
        float ev=(float)Math.Clamp(Math.Log2(target/meter),MinEv,MaxEv);
        return new(true,ev,meter,target,valid,invalid,cols,rows,Low*100,High*100,counts);
    }
}
