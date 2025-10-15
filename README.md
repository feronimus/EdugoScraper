
## Usage flow
1. Optionally manage the teacher list local file default_teachers.txt  
2. Pick the reporting month  
3. Choose lesson types MacMillan Just Speak or Exam or Permanent  
4. Choose headless or visible browser  
5. Select the teachers to include and start

## Output
Results are written under a per month folder inside EdugoRuns on your Desktop  
Windows fallback path is C:\EdugoRuns  
Linux and macOS fallback path is /tmp/edugo_runs

Structure
* Demo_Totals  
  * Teacher_Totals_MacMillan_JustSpeak_YYYY_MM.xlsx  
  * Teacher_Totals_Demo_Exam_YYYY_MM.xlsx  
* Teachers_Analytics  
  * Teachers_Analytics_YYYY_MM.xlsx  
  * One Demo_Conversions workbook per teacher

## Configuration
Credentials and default options are read from ScrapeSettings at runtime.  
You can also manage the teacher list from the CLI or by editing default_teachers.txt

## Known limits
* Terminations are not usable yet kept only for reference in a Deprecated termination region
* Login may show a dashboard popup that you must close manually

## Safety and etiquette
This tool drives a real browser against Edugo. Use it only with permission and respect rate limits and terms of service.

## License
MIT
