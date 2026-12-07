#include <Servo.h>
#include <SPI.h>
#include "Ucglib.h" //如果提示出错！提示出错！请按Ctrl+Shift+I 从 库管理器中搜索 ucglib，并安装即可。

#define  trigPin   6          //超声波模块的Trig口 6#
#define  echoPin   2          //★★ 超声波模块的echo口，改接到 D2（硬件中断腳，Uno只有D2/D3支援，D3已被伺服马达占用）
#define  ServoPin  3          //底座舵机端口 3#
int Ymax = 128;               //屏幕的竖向像素数
int Xmax = 160;               //屏幕的横向像素数
int Xcent = Xmax / 2;         //x中位
int base = 118;               //基线高度
int scanline = 105;           //雷达扫描线长度
int distance_min = 100;         // by Oscar

// ★★ 每次掃描移動的角度。原本固定是2，改大可以讓掃描視覺上更快，
//    但角度取樣會變粗（回波點密度降低）。可依需求調整，例如 2/4/5/6。
//    注意：伺服马达本身有物理转速上限，调到超过马达能跟上的速度不会再更快。
int SCAN_STEP;
const int SCAN_STEP_BIG = 8;
const int SCAN_STEP_SMALL = 2;


// ★★ HC-SR04 建议两次触发间隔至少60ms，避免上一次回波余振还没消失
//    就送出新触发，造成读数不准（这很可能是distance量不准的元凶之一）
const unsigned long PING_INTERVAL_US = 60000UL;
// ★★ 单次量测逾时时间（微秒）
const unsigned long ECHO_TIMEOUT_US = 20000UL;

// ★★ 中断服务程式(ISR)用的共享变数，一定要加 volatile
volatile unsigned long isr_echoStart = 0;
volatile unsigned long isr_echoDuration = 0;
volatile bool isr_newReading = false;

unsigned long lastPingSentTime = 0;
bool waitingForEcho = false;
int currentDistance = 999; // 目前可用的最新距离值，非阻塞更新

// ★★ echo腳位电位变化时触发：上升缘记录开始时间，下降缘算出回波经过的时间
void echoISR() {
  if (digitalRead(echoPin) == HIGH) {
    isr_echoStart = micros();
  } else {
    isr_echoDuration = micros() - isr_echoStart;
    isr_newReading = true;
  }
}

Servo baseServo;
Ucglib_ST7735_18x128x160_HWSPI ucg(/*cd=*/ 9, /*cs=*/ 10, /*reset=*/ 8);

// ★★ 记录每个角度上一次画的回波点坐标，用来精准清除舊点，取代整格清屏
#define NO_POINT 255
uint8_t prevPointX[181];
uint8_t prevPointY[181];

// ★★ 背景补画拆成小步骤，分散到每次角度扫描中执行，取代整格清屏+一次性重画
#define HEAL_STEPS 5
int healIndex = 0;

void setup(void)
{

  ucg.begin(UCG_FONT_MODE_SOLID); //初始化屏幕
  ucg.setRotate90();              //设置成横屏  如果屏幕显示方向是反的，可以修改函数 setRotate90 或 setRotate270

  pinMode(trigPin, OUTPUT);       //设置trigPin端口模式
  pinMode(echoPin, INPUT);        //设置echoPin端口模式
  attachInterrupt(digitalPinToInterrupt(echoPin), echoISR, CHANGE); //★★ 挂载中断，非阻塞接收回波
  Serial.begin(9600);             //设置串口传输率
  baseServo.attach(ServoPin);     //初始化舵机

  for (int i = 0; i <= 180; i++) {
    prevPointX[i] = NO_POINT;
    prevPointY[i] = NO_POINT;
  }

  //欢迎屏幕
  ucg.setFontMode(UCG_FONT_MODE_TRANSPARENT);
  ucg.setColor(0, 0, 100, 0);
  ucg.setColor(1, 0, 100, 0);
  ucg.setColor(2, 20, 20, 20);
  ucg.setColor(3, 20, 20, 20);
  ucg.drawGradientBox(0, 0, 160, 128);
  ucg.setPrintDir(0);
  ucg.setColor(0, 5, 0);
  ucg.setPrintPos(27, 42);
  ucg.setFont(ucg_font_logisoso18_tf);
  ucg.print("Mini Radar");
  ucg.setColor(0, 255, 0);
  ucg.setPrintPos(25, 40);
  ucg.print("Mini Radar");
  ucg.setFont(ucg_font_helvB08_tf);
  ucg.setColor(20, 255, 20);
  ucg.setPrintPos(40, 100);
  ucg.print("TEST...");
  //baseServo.write(90);

  //测试底座的运行情况，注意检测底座位置和转动姿态，是否有卡住（或者导线缠绕）的情况。
  for (int x = baseServo.read(); x > 0; x -= 5)
  { baseServo.write(x);
    delay(50);
  }

  for (int x = 0; x < 180; x += 5)
  { baseServo.write(x);
    delay(50);
  }
  ucg.print("OK!");
  delay(150);
  ucg.setColor(0, 0, 0, 0);
  ucg.setColor(1, 0, 0, 0);
  ucg.setColor(2, 0, 0, 0);
  ucg.setColor(3, 0, 0, 0);
  ucg.drawGradientBox(0, 0, 160, 128);
  delay(100);

  //清屏
  //ucg.clearScreen();
  cls();
  ucg.setFontMode(UCG_FONT_MODE_SOLID);
  ucg.setFont(ucg_font_orgv01_hr);

  // ★★ 开机时：纯装饰元素画一次（之后永不重画，避免残留）
  drawStaticDecor();
  // ★★ 会被扫描动作波及的背景元素，也先完整画一次
  for (int s = 0; s < HEAL_STEPS; s++) healBackgroundStep(s);

}


void cls()
{
  //清屏（只在开机时呼叫一次，loop()里不会再呼叫）
  ucg.clearScreen();
  /*
    ucg.setColor(0, 0, 0, 0);
    for(int s=0;s<128;s++)
    {
    ucg.drawHLine(0,s,160);
    delay(1);
    }
  */
  //ucg.drawBox(0, 0, 160, 60);

}


// ★★ 非阻塞量测：视情况决定要不要送出新的一次触发（每PING_INTERVAL_US才送一次，
//    符合HC-SR04建议间隔，避免回波余振互相干扰），並「立刻」回传目前最新可用的
//    距离值，绝不等待回波，取代原本会卡住的 pulseIn()。
int updateDistanceNonBlocking()
{
  unsigned long now = micros();

  if (!waitingForEcho && (now - lastPingSentTime >= PING_INTERVAL_US)) {
    digitalWrite(trigPin, LOW);
    delayMicroseconds(2);
    digitalWrite(trigPin, HIGH);
    delayMicroseconds(10);
    digitalWrite(trigPin, LOW);
    lastPingSentTime = now;
    waitingForEcho = true;
  }

  if (waitingForEcho) {
    noInterrupts();
    bool got = isr_newReading;
    unsigned long dur = isr_echoDuration;
    interrupts();

    if (got) {
      noInterrupts();
      isr_newReading = false;
      interrupts();
      currentDistance = dur * 0.036 / 2;
      waitingForEcho = false;
    } else if (now - lastPingSentTime > ECHO_TIMEOUT_US) {
      currentDistance = 999; // 逾时视为超出范围
      waitingForEcho = false;
    }
  }

  return currentDistance; // 立刻回传，绝不阻塞
}

void fix_font()
{
  ucg.setColor(0, 180, 0);
  ucg.setPrintPos(70, 14);
  ucg.print("1.20");
  ucg.setPrintPos(70, 52);
  ucg.print("0.80");
  ucg.setPrintPos(70, 90);
  ucg.print("0.40");
}

// ★★ 纯装饰、不会被扫描线/回波点波及的元素，只在 setup() 画一次
void drawStaticDecor()
{
  //画一些装饰性图案
  ucg.setColor(0, 200, 0);
  ucg.drawLine(0, 0, 0, 18);
  for (int i = 0; i < 5; i++)
  {
    ucg.setColor(0, random(200) + 50, 0);
    ucg.drawBox(2, i * 4, random(14) + 2, 3);
  }

  ucg.setColor(0, 180, 0);
  ucg.drawFrame(146, 0, 14, 14);
  ucg.setColor(0, 60, 0);
  ucg.drawHLine(148, 0, 10);
  ucg.drawVLine(146, 2, 10);
  ucg.drawHLine(148, 13, 10);
  ucg.drawVLine(159, 2, 10);

  ucg.setColor(0, 220, 0);
  ucg.drawBox(148, 2, 4, 4);
  ucg.drawBox(148, 8, 4, 4);
  ucg.drawBox(154, 8, 4, 4);
  ucg.setColor(0, 100, 0);
  ucg.drawBox(154, 2, 4, 4);

  ucg.setColor(0, 90, 0);
  ucg.drawTetragon(62, 123, 58, 127, 98, 127, 102, 123);
  ucg.setColor(0, 160, 0);
  ucg.drawTetragon(67, 123, 63, 127, 93, 127, 97, 123);
  ucg.setColor(0, 210, 0);
  ucg.drawTetragon(72, 123, 68, 127, 88, 127, 92, 123);
}

// ★★ 会被扫描线/回波点清除动作波及的背景元素，拆成 5 小步分散补画，
//    取代原本 fix() 一次性画完所有内容造成的批次停顿
void healBackgroundStep(int step)
{
  switch (step) {
    case 0:
      ucg.setColor(0, 40, 0);
      //画基线圆盘
      ucg.drawDisc(Xcent, base + 1, 3, UCG_DRAW_ALL);
      ucg.drawCircle(Xcent, base + 1, 115, UCG_DRAW_UPPER_LEFT);
      ucg.drawCircle(Xcent, base + 1, 115, UCG_DRAW_UPPER_RIGHT);
      break;

    case 1:
      ucg.setColor(0, 40, 0);
      ucg.drawCircle(Xcent, base + 1, 78, UCG_DRAW_UPPER_LEFT);
      ucg.drawCircle(Xcent, base + 1, 78, UCG_DRAW_UPPER_RIGHT);
      ucg.drawCircle(Xcent, base + 1, 40, UCG_DRAW_UPPER_LEFT);
      ucg.drawCircle(Xcent, base + 1, 40, UCG_DRAW_UPPER_RIGHT);
      ucg.drawLine(0, base + 1, Xmax, base + 1);
      break;

    case 2:
      //画刻度表 前半段
      ucg.setColor(0, 120, 0);
      for (int i = 40; i < 90; i += 2)
      {
        if (i % 10 == 0)
          ucg.drawLine(105 * cos(radians(i)) + Xcent, base - 105 * sin(radians(i)) , 113 * cos(radians(i)) + Xcent, base - 113 * sin(radians(i)));
        else
          ucg.drawLine(110 * cos(radians(i)) + Xcent, base - 110 * sin(radians(i)) , 113 * cos(radians(i)) + Xcent, base - 113 * sin(radians(i)));
      }
      break;

    case 3:
      //画刻度表 后半段
      ucg.setColor(0, 120, 0);
      for (int i = 90; i < 140; i += 2)
      {
        if (i % 10 == 0)
          ucg.drawLine(105 * cos(radians(i)) + Xcent, base - 105 * sin(radians(i)) , 113 * cos(radians(i)) + Xcent, base - 113 * sin(radians(i)));
        else
          ucg.drawLine(110 * cos(radians(i)) + Xcent, base - 110 * sin(radians(i)) , 113 * cos(radians(i)) + Xcent, base - 113 * sin(radians(i)));
      }
      break;

    case 4:
      // 刻度文字（会被扫描线经过时盖掉，需要常常补画）
      fix_font();
      break;
  }
}

// ★★ 角度防呆：夹在0~180度之间，避免SCAN_STEP设成非4的倍数(如5、6)时
//    边界算出负角度或超过180度，导致线画到雷达扇形范围以外的怪异位置
int clampAngle(int a)
{
  if (a < 0) return 0;
  if (a > 180) return 180;
  return a;
}

// ★★ 掃描迴圈中斷(物體偵測break)或正常跑完時，最後1~2條「還沒輪到被清除」
//    的拖尾線會卡在螢幕上（因為清除靠連續3線overwrite機制，一旦中斷就斷鏈）。
//    这个函式用来补画黑线，主动清掉这些残留。
void eraseTrailLine(int angle)
{
  angle = clampAngle(angle);
  ucg.setColor(0, 0, 0);
  ucg.drawLine(Xcent, base, scanline * cos(radians(angle)) + Xcent, base - scanline * sin(radians(angle)));
}

// 画回波光点前，先清掉「这个角度」上一次留下的舊光点（只清1~2像素范围），
// 取代整格清屏
void drawEchoPoint(int angle, int px, int py, int r, int cr, int cg, int cb)
{
  if (prevPointX[angle] != NO_POINT) {
    ucg.setColor(0, 0, 0);
    ucg.drawDisc(prevPointX[angle], prevPointY[angle], r + 1, UCG_DRAW_ALL);
  }

  // 边界检查：角度接近180度时算出的座标可能是负值，超出畫面范围就跳过
  if (px < 0 || px > (Xmax - 1) || py < 0 || py > (Ymax - 1)) {
    prevPointX[angle] = NO_POINT;
    return;
  }

  ucg.setColor(cr, cg, cb);
  ucg.drawDisc(px, py, r, UCG_DRAW_ALL);

  prevPointX[angle] = (uint8_t)px;
  prevPointY[angle] = (uint8_t)py;
}


void loop(void)
{

  int distance;

  //开始正向扫描-------------------------------------------------------
  // ★★ 移除了这里原本的 fix(); fix_font();
  //    背景已经在 setup() 画过一次，不需要每轮重画

  // by Oscar
  // -------------------------------------------
  static int is_obj = 0;  // 是否有偵測到物體
  static int temp_x = 180;  // 將目前的 x 暫存起來給下一個迴圈用
  static int jump_loop = 0;  // 若為 1 則表示要用 break 跳出此迴圈
  // -------------------------------------------
  int lastX = 180; // ★★ 記錄這次迴圈最後執行到的角度，用來清理殘留拖尾線

  if(jump_loop == 1)
    SCAN_STEP = SCAN_STEP_SMALL;
  else
    SCAN_STEP = SCAN_STEP_BIG;

  //for (int x = 180; x > 4; x -= SCAN_STEP) {  //★★底座舵机从180~0度循环， 这个角度可以调整，需要什么角度，就填写上去
  for (int x = 180; x > 4; x -= SCAN_STEP) {  //★★底座舵机从180~0度循环， 这个角度可以调整，需要什么角度，就填写上去
      // by Ocscar
    // -------------------------------------------
    if(jump_loop == 1)
    {
      x = temp_x;
      jump_loop = 0;
    }
    // -------------------------------------------
    lastX = x; // ★★ 每次迭代都更新，迴圈結束(不管break或跑完)後可拿到正確的最後角度
    baseServo.write(x);             //调整舵机角度

    //绘制雷达扫描线
    int f = clampAngle(x - 2 * SCAN_STEP);
    ucg.setColor(0, 255, 0);
    ucg.drawLine(Xcent, base, scanline * cos(radians(f)) + Xcent, base - scanline * sin(radians(f)));
    f = clampAngle(f + SCAN_STEP);
    ucg.setColor(0, 128, 0);
    ucg.drawLine(Xcent, base, scanline * cos(radians(f)) + Xcent, base - scanline * sin(radians(f)));
    f = clampAngle(f + SCAN_STEP);
    ucg.setColor(0, 0, 0);
    ucg.drawLine(Xcent, base, scanline * cos(radians(f)) + Xcent, base - scanline * sin(radians(f)));
    ucg.setColor(0, 200, 0);

    //测距
    distance = updateDistanceNonBlocking();

    //根据测得距离在对应位置画点（★★改用 drawEchoPoint 精准清除舊点）
    if (distance < 100)
    {
      drawEchoPoint(x, distance * cos(radians(x)) + Xcent, -distance * sin(radians(x)) + base, 1, 255, 0, 0);
    }
    else
    { //超过1米以上的，用黄色画在边缘区域示意
      drawEchoPoint(x, 116 * cos(radians(x)) + Xcent, -116 * sin(radians(x)) + base, 1, 255, 255, 0);
    }

    // ★★ 每次扫描顺便补画一小块背景，取代批次补画
    healBackgroundStep(healIndex);
    healIndex = (healIndex + 1) % HEAL_STEPS;

    //调试代码，输出角度和测距值
    //  Serial.print(x);
    //  Serial.print("    ,   ");
    //  Serial.println(distance);
    //SerialOutput(x, distance);
    //SerialOutput(x, distance, jump_loop);
    //SerialOutput(x, distance, is_obj);
    //SerialOutput(x, distance, is_obj, jump_loop);

    if (x > 70 and x < 110)  fix_font();  //扫描线和数字重合时，重绘数字

    ucg.setColor(0, 155,  0);
    ucg.setPrintPos(0, 126);
    ucg.print("DEG: ");
    ucg.setPrintPos(24, 126);
    ucg.print(x);
    ucg.print("  ");
    ucg.setPrintPos(125, 126);
    ucg.print("  ");
    ucg.print(distance);
    ucg.print("cm  ");
       
    // by Ocscar
    // -------------------------------------------
    if (is_obj == 0)
    {
      if(distance <= distance_min)
      {
        is_obj = 1;
      }
      else
      {
        is_obj = 0;
      }
    }
    else // is_obj == 1
    {
      if(distance <= distance_min)
      {
        is_obj = 1;
      }
      else
      {
        is_obj = 0;
        temp_x = x;
        jump_loop = 1;
        break;
      }
    }
    // -------------------------------------------

    //调试代码，输出角度和测距值
    //SerialOutput(x, distance, is_obj);
    SerialOutput(x, distance, is_obj, SCAN_STEP);
  }
  if (is_obj == 1)
  {
    is_obj = 0;
    temp_x = 0;
    SerialOutput(temp_x, distance, is_obj, SCAN_STEP);
  }
  //ucg.clearScreen();  //清屏 如果arduino供电不足，可能会引起白屏（显示信号中断）可以用 cls();函数代替 ucg.clearScreen();
  // ★★ 补画黑线清掉最后1~2条还没被清除的拖尾线（正向扫描f=x-2*STEP,x-STEP,x，用同样offset清）
  eraseTrailLine(lastX - SCAN_STEP);
  eraseTrailLine(lastX - 2 * SCAN_STEP);
  delay(1);             //★★调整扫描的速递，增大就变慢
  // ★★ 移除了这里原本的 cls();  ——不再整格清屏，消除方向切换时的停顿


  // by Oscar
  // -------------------------------------------
  is_obj = 0;  // 是否有偵測到物體
  // temp_x = 180;  // 將目前的 x 暫存起來給下一個迴圈用
  // jump_loop = 0;  // 若為 1 則表示要用 break 跳出此迴圈
  // -------------------------------------------

  //开始反向扫描-------------------------------------------------------

  // ★★ 移除了这里原本的 fix(); fix_font();
  lastX = 1; // ★★ 重置給反向掃描用

  if(jump_loop == 1)
    SCAN_STEP = SCAN_STEP_SMALL;
  else
    SCAN_STEP = SCAN_STEP_BIG;

  //for (int x = 1; x < 176; x += SCAN_STEP) {  //★★这个角度可以调整，需要什么角度，就填写上去
  for (int x = 1; x < 176; x += SCAN_STEP) {  //★★这个角度可以调整，需要什么角度，就填写上去
    // by Ocscar
    // -------------------------------------------
    if(jump_loop == 1)
    {
      x = temp_x;
      jump_loop = 0;
    }
    // -------------------------------------------
    lastX = x; // ★★ 每次迭代都更新
    baseServo.write(x);             //调整舵机角度

    //绘制雷达扫描线
    int f = clampAngle(x + 2 * SCAN_STEP);
    ucg.setColor(0, 255, 0);
    ucg.drawLine(Xcent, base, scanline * cos(radians(f)) + Xcent, base - scanline * sin(radians(f)));
    f = clampAngle(f - SCAN_STEP);
    ucg.setColor(0, 128, 0);
    ucg.drawLine(Xcent, base, scanline * cos(radians(f)) + Xcent, base - scanline * sin(radians(f)));
    f = clampAngle(f - SCAN_STEP);
    ucg.setColor(0, 0, 0);
    ucg.drawLine(Xcent, base, scanline * cos(radians(f)) + Xcent, base - scanline * sin(radians(f)));
    ucg.setColor(0, 200, 0);
    //测距
    distance = updateDistanceNonBlocking();

    //根据测得距离在对应位置画点（★★改用 drawEchoPoint 精准清除舊点）
    if (distance < 100)
    {
      drawEchoPoint(x, distance * cos(radians(x)) + Xcent, -distance * sin(radians(x)) + base, 1, 255, 0, 0);
    }
    else
    { //超过1米以上的，用黄色画在边缘区域示意
      drawEchoPoint(x, 116 * cos(radians(x)) + Xcent, -116 * sin(radians(x)) + base, 1, 255, 255, 0);
    }

    // ★★ 每次扫描顺便补画一小块背景
    healBackgroundStep(healIndex);
    healIndex = (healIndex + 1) % HEAL_STEPS;

    //调试代码，输出角度和测距值
    // Serial.print(x);
    //  Serial.print("    ,   ");
    //  Serial.println(distance);

    //SerialOutput(x, distance);
    //SerialOutput(x, distance, jump_loop);
    //SerialOutput(x, distance, is_obj);
    //SerialOutput(x, distance, is_obj, jump_loop);

    if (x > 70 and x < 110)  fix_font();  //扫描线和数字重合时，重绘数字

    ucg.setColor(0, 155,  0);
    ucg.setPrintPos(0, 126);
    ucg.print("DEG: ");
    ucg.setPrintPos(24, 126);
    ucg.print(x);
    ucg.print("  ");
    ucg.setPrintPos(125, 126);
    ucg.print("  ");
    ucg.print(distance);
    ucg.print("cm   ");

    // by Ocscar
    // -------------------------------------------
    if (is_obj == 0)
    {
      if(distance <= distance_min)
      {
        is_obj = 1;
      }
      else
      {
        is_obj = 0;
      }
    }
    else // is_obj == 1
    {
      if(distance <= distance_min)
      {
        is_obj = 1;
      }
      else
      {
        is_obj = 0;
        temp_x = x;
        jump_loop = 1;
        break;
      }
    }
    // -------------------------------------------
    // by Oscar
        //调试代码，输出角度和测距值
    // Serial.print(x);
    //  Serial.print("    ,   ");
    //  Serial.println(distance);

    //SerialOutput(x, distance);
    //SerialOutput(x, distance, jump_loop);
    //SerialOutput(x, distance, is_obj);
    SerialOutput(x, distance, is_obj, SCAN_STEP);
  }

  if (is_obj == 1)
  {
    is_obj = 0;
    temp_x = 180;
    SerialOutput(temp_x, distance, is_obj, SCAN_STEP);
  }
  //ucg.clearScreen(); //
  // ★★ 补画黑线清掉最后1~2条还没被清除的拖尾线（反向扫描f=x+2*STEP,x+STEP,x，用同样offset清）
  eraseTrailLine(lastX + SCAN_STEP);
  eraseTrailLine(lastX + 2 * SCAN_STEP);
  delay(1); //★★调整扫描的速递，增大就变慢
  // ★★ 移除了这里原本的 cls();  ——同理不再整格清屏


}


//void SerialOutput(const int angle, const int distance, const int is_obj)
void SerialOutput(const int angle, const int distance, const int is_obj, const int SCAN_STEP)
{
  // ★★ 改用直接 print，取代 String 拼接，避免长时间运行的记忆体碎片化风险
  Serial.print(angle);
  Serial.print(",");
  Serial.print(distance);
  Serial.print(",");
  Serial.print(is_obj);
  Serial.print(",");
  Serial.println(SCAN_STEP);
}
