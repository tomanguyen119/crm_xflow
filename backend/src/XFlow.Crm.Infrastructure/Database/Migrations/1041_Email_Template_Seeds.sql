-- Example email templates from the specification (PHẦN IV.1), vi + en, built with the email designer (DesignJson is the source;
-- Body / TextBody are its generated HTML / plain text). Inserted only when the code/language does not exist yet. Generated with EmailDesigner.
-- "Email gửi báo giá" and "Email nhắc gia hạn bảo trì" already exist as QUOTATION_SEND and MAINTENANCE_EXPIRING.

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PRODUCT_INTRO_HRONLINE' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PRODUCT_INTRO_HRONLINE', 'EMAIL', 'MARKETING', 'vi', N'Giới thiệu HrOnline', N'Giới thiệu HrOnline – phần mềm quản trị nhân sự',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">HrOnline: phần mềm quản trị nhân sự: hồ sơ nhân viên, chấm công, tính lương, bảo hiểm và đánh giá</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">HrOnline</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính chào {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI xin giới thiệu <strong>HrOnline</strong> – phần mềm quản trị nhân sự: hồ sơ nhân viên, chấm công, tính lương, bảo hiểm và đánh giá.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">HrOnline giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://hronline.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Tìm hiểu HrOnline</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 'HRONLINE',
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"HrOnline: phần mềm quản trị nhân sự: hồ sơ nhân viên, chấm công, tính lương, bảo hiểm và đánh giá"},"blocks":[{"type":"header","title":"HrOnline","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính chào {{fullName}},\n\nxFlow AI xin giới thiệu **HrOnline** – phần mềm quản trị nhân sự: hồ sơ nhân viên, chấm công, tính lương, bảo hiểm và đánh giá.\n\nHrOnline giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định."},{"type":"button","label":"Tìm hiểu HrOnline","href":"https://hronline.vn","align":"left"},{"type":"text","text":"Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'HrOnline

Kính chào {{fullName}},

xFlow AI xin giới thiệu HrOnline – phần mềm quản trị nhân sự: hồ sơ nhân viên, chấm công, tính lương, bảo hiểm và đánh giá.

HrOnline giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định.

Tìm hiểu HrOnline: https://hronline.vn

Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PRODUCT_INTRO_HRONLINE' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PRODUCT_INTRO_HRONLINE', 'EMAIL', 'MARKETING', 'en', N'HrOnline introduction', N'Introducing HrOnline – HR management software',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">HrOnline: HR management software: employee records, time &amp; attendance, payroll, insurance and performance reviews</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">HrOnline</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI would like to introduce <strong>HrOnline</strong> – HR management software: employee records, time &amp; attendance, payroll, insurance and performance reviews.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">HrOnline helps businesses digitise their processes, reduce manual work and get real-time figures for decisions.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://hronline.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Discover HrOnline</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 'HRONLINE',
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"HrOnline: HR management software: employee records, time & attendance, payroll, insurance and performance reviews"},"blocks":[{"type":"header","title":"HrOnline","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{fullName}},\n\nxFlow AI would like to introduce **HrOnline** – HR management software: employee records, time & attendance, payroll, insurance and performance reviews.\n\nHrOnline helps businesses digitise their processes, reduce manual work and get real-time figures for decisions."},{"type":"button","label":"Discover HrOnline","href":"https://hronline.vn","align":"left"},{"type":"text","text":"If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'HrOnline

Dear {{fullName}},

xFlow AI would like to introduce HrOnline – HR management software: employee records, time & attendance, payroll, insurance and performance reviews.

HrOnline helps businesses digitise their processes, reduce manual work and get real-time figures for decisions.

Discover HrOnline: https://hronline.vn

If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PRODUCT_INTRO_CONBASE' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PRODUCT_INTRO_CONBASE', 'EMAIL', 'MARKETING', 'vi', N'Giới thiệu ConBase', N'Giới thiệu ConBase – phần mềm quản lý thi công xây dựng',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">ConBase: phần mềm quản lý thi công xây dựng: tiến độ, khối lượng, vật tư, nhật ký công trường và nghiệm thu</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">ConBase</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính chào {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI xin giới thiệu <strong>ConBase</strong> – phần mềm quản lý thi công xây dựng: tiến độ, khối lượng, vật tư, nhật ký công trường và nghiệm thu.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">ConBase giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://conbase.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Tìm hiểu ConBase</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 'CONBASE',
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"ConBase: phần mềm quản lý thi công xây dựng: tiến độ, khối lượng, vật tư, nhật ký công trường và nghiệm thu"},"blocks":[{"type":"header","title":"ConBase","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính chào {{fullName}},\n\nxFlow AI xin giới thiệu **ConBase** – phần mềm quản lý thi công xây dựng: tiến độ, khối lượng, vật tư, nhật ký công trường và nghiệm thu.\n\nConBase giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định."},{"type":"button","label":"Tìm hiểu ConBase","href":"https://conbase.vn","align":"left"},{"type":"text","text":"Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'ConBase

Kính chào {{fullName}},

xFlow AI xin giới thiệu ConBase – phần mềm quản lý thi công xây dựng: tiến độ, khối lượng, vật tư, nhật ký công trường và nghiệm thu.

ConBase giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định.

Tìm hiểu ConBase: https://conbase.vn

Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PRODUCT_INTRO_CONBASE' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PRODUCT_INTRO_CONBASE', 'EMAIL', 'MARKETING', 'en', N'ConBase introduction', N'Introducing ConBase – construction management software',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">ConBase: construction management software: schedules, quantities, materials, site diaries and acceptance</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">ConBase</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI would like to introduce <strong>ConBase</strong> – construction management software: schedules, quantities, materials, site diaries and acceptance.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">ConBase helps businesses digitise their processes, reduce manual work and get real-time figures for decisions.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://conbase.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Discover ConBase</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 'CONBASE',
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"ConBase: construction management software: schedules, quantities, materials, site diaries and acceptance"},"blocks":[{"type":"header","title":"ConBase","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{fullName}},\n\nxFlow AI would like to introduce **ConBase** – construction management software: schedules, quantities, materials, site diaries and acceptance.\n\nConBase helps businesses digitise their processes, reduce manual work and get real-time figures for decisions."},{"type":"button","label":"Discover ConBase","href":"https://conbase.vn","align":"left"},{"type":"text","text":"If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'ConBase

Dear {{fullName}},

xFlow AI would like to introduce ConBase – construction management software: schedules, quantities, materials, site diaries and acceptance.

ConBase helps businesses digitise their processes, reduce manual work and get real-time figures for decisions.

Discover ConBase: https://conbase.vn

If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PRODUCT_INTRO_LANDCORE' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PRODUCT_INTRO_LANDCORE', 'EMAIL', 'MARKETING', 'vi', N'Giới thiệu LandCore', N'Giới thiệu LandCore – phần mềm quản lý kinh doanh bất động sản',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">LandCore: phần mềm quản lý kinh doanh bất động sản: quỹ căn, giữ chỗ, hợp đồng, công nợ và đại lý</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">LandCore</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính chào {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI xin giới thiệu <strong>LandCore</strong> – phần mềm quản lý kinh doanh bất động sản: quỹ căn, giữ chỗ, hợp đồng, công nợ và đại lý.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">LandCore giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://landcore.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Tìm hiểu LandCore</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 'LANDCORE',
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"LandCore: phần mềm quản lý kinh doanh bất động sản: quỹ căn, giữ chỗ, hợp đồng, công nợ và đại lý"},"blocks":[{"type":"header","title":"LandCore","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính chào {{fullName}},\n\nxFlow AI xin giới thiệu **LandCore** – phần mềm quản lý kinh doanh bất động sản: quỹ căn, giữ chỗ, hợp đồng, công nợ và đại lý.\n\nLandCore giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định."},{"type":"button","label":"Tìm hiểu LandCore","href":"https://landcore.vn","align":"left"},{"type":"text","text":"Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'LandCore

Kính chào {{fullName}},

xFlow AI xin giới thiệu LandCore – phần mềm quản lý kinh doanh bất động sản: quỹ căn, giữ chỗ, hợp đồng, công nợ và đại lý.

LandCore giúp doanh nghiệp số hóa quy trình, giảm thao tác thủ công và có số liệu tức thời để ra quyết định.

Tìm hiểu LandCore: https://landcore.vn

Nếu anh/chị muốn trao đổi về nhu cầu của {{companyName}}, chỉ cần trả lời email này – chuyên viên tư vấn của chúng tôi sẽ liên hệ.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PRODUCT_INTRO_LANDCORE' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PRODUCT_INTRO_LANDCORE', 'EMAIL', 'MARKETING', 'en', N'LandCore introduction', N'Introducing LandCore – real-estate sales management software',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">LandCore: real-estate sales management software: inventory, reservations, contracts, receivables and agents</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">LandCore</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI would like to introduce <strong>LandCore</strong> – real-estate sales management software: inventory, reservations, contracts, receivables and agents.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">LandCore helps businesses digitise their processes, reduce manual work and get real-time figures for decisions.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://landcore.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Discover LandCore</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 'LANDCORE',
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"LandCore: real-estate sales management software: inventory, reservations, contracts, receivables and agents"},"blocks":[{"type":"header","title":"LandCore","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{fullName}},\n\nxFlow AI would like to introduce **LandCore** – real-estate sales management software: inventory, reservations, contracts, receivables and agents.\n\nLandCore helps businesses digitise their processes, reduce manual work and get real-time figures for decisions."},{"type":"button","label":"Discover LandCore","href":"https://landcore.vn","align":"left"},{"type":"text","text":"If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'LandCore

Dear {{fullName}},

xFlow AI would like to introduce LandCore – real-estate sales management software: inventory, reservations, contracts, receivables and agents.

LandCore helps businesses digitise their processes, reduce manual work and get real-time figures for decisions.

Discover LandCore: https://landcore.vn

If you would like to discuss the needs of {{companyName}}, simply reply to this email and our consultant will get in touch.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='DEMO_INVITATION' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('DEMO_INVITATION', 'EMAIL', 'MARKETING', 'vi', N'Mời đăng ký demo', N'Mời anh/chị đăng ký buổi demo {{productName}}',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">Đăng ký buổi demo trực tuyến cùng chuyên viên xFlow AI</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Đăng ký demo</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính chào {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI trân trọng mời anh/chị đăng ký một buổi <strong>demo trực tuyến</strong> {{productName}}, trình bày trên chính quy trình của doanh nghiệp anh/chị.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Buổi demo do chuyên viên tư vấn thực hiện và anh/chị có thể đặt câu hỏi trực tiếp.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://xflow.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Đăng ký demo</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Anh/chị cũng có thể trả lời email này để chọn thời gian phù hợp.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"Đăng ký buổi demo trực tuyến cùng chuyên viên xFlow AI"},"blocks":[{"type":"header","title":"Đăng ký demo","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính chào {{fullName}},\n\nxFlow AI trân trọng mời anh/chị đăng ký một buổi **demo trực tuyến** {{productName}}, trình bày trên chính quy trình của doanh nghiệp anh/chị.\n\nBuổi demo do chuyên viên tư vấn thực hiện và anh/chị có thể đặt câu hỏi trực tiếp."},{"type":"button","label":"Đăng ký demo","href":"https://xflow.vn","align":"left"},{"type":"text","text":"Anh/chị cũng có thể trả lời email này để chọn thời gian phù hợp.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'Đăng ký demo

Kính chào {{fullName}},

xFlow AI trân trọng mời anh/chị đăng ký một buổi demo trực tuyến {{productName}}, trình bày trên chính quy trình của doanh nghiệp anh/chị.

Buổi demo do chuyên viên tư vấn thực hiện và anh/chị có thể đặt câu hỏi trực tiếp.

Đăng ký demo: https://xflow.vn

Anh/chị cũng có thể trả lời email này để chọn thời gian phù hợp.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='DEMO_INVITATION' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('DEMO_INVITATION', 'EMAIL', 'MARKETING', 'en', N'Demo invitation', N'Book your {{productName}} demo',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#f4f5f7">Book an online demo with an xFlow AI consultant</div><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Book a demo</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI invites you to book an <strong>online demo</strong> of {{productName}}, walking through your own business processes.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">The demo is run by one of our consultants and you can ask questions live.</p></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><table role="presentation" cellpadding="0" cellspacing="0" border="0" style="display:inline-table;"><tr><td align="center" bgcolor="#2563eb" style="border-radius:6px;background-color:#2563eb;"><a href="https://xflow.vn" target="_blank" style="display:inline-block;padding:12px 28px;font-size:15px;line-height:20px;font-weight:bold;color:#ffffff;text-decoration:none;border-radius:6px;">Book a demo</a></td></tr></table></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">You can also reply to this email to pick a convenient time.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb","preheader":"Book an online demo with an xFlow AI consultant"},"blocks":[{"type":"header","title":"Book a demo","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{fullName}},\n\nxFlow AI invites you to book an **online demo** of {{productName}}, walking through your own business processes.\n\nThe demo is run by one of our consultants and you can ask questions live."},{"type":"button","label":"Book a demo","href":"https://xflow.vn","align":"left"},{"type":"text","text":"You can also reply to this email to pick a convenient time.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'Book a demo

Dear {{fullName}},

xFlow AI invites you to book an online demo of {{productName}}, walking through your own business processes.

The demo is run by one of our consultants and you can ask questions live.

Book a demo: https://xflow.vn

You can also reply to this email to pick a convenient time.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CONSULTATION_REMINDER' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('CONSULTATION_REMINDER', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Nhắc lịch tư vấn', N'Nhắc lịch: {{taskTitle}} lúc {{dueAt}}',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Nhắc lịch tư vấn</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính chào {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI xin nhắc lịch hẹn của anh/chị:</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;"><strong>{{taskTitle}}</strong><br>Thời gian: <strong>{{dueAt}}</strong></p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Nếu anh/chị cần đổi lịch, vui lòng trả lời email này.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Nhắc lịch tư vấn","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính chào {{fullName}},\n\nxFlow AI xin nhắc lịch hẹn của anh/chị:\n\n**{{taskTitle}}**\nThời gian: **{{dueAt}}**\n\nNếu anh/chị cần đổi lịch, vui lòng trả lời email này.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'Nhắc lịch tư vấn

Kính chào {{fullName}},

xFlow AI xin nhắc lịch hẹn của anh/chị:

{{taskTitle}}
Thời gian: {{dueAt}}

Nếu anh/chị cần đổi lịch, vui lòng trả lời email này.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CONSULTATION_REMINDER' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('CONSULTATION_REMINDER', 'EMAIL', 'TRANSACTIONAL', 'en', N'Consultation reminder', N'Reminder: {{taskTitle}} at {{dueAt}}',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Consultation reminder</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{fullName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">This is a reminder of your appointment with xFlow AI:</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;"><strong>{{taskTitle}}</strong><br>Time: <strong>{{dueAt}}</strong></p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">If you need to reschedule, please reply to this email.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Consultation reminder","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{fullName}},\n\nThis is a reminder of your appointment with xFlow AI:\n\n**{{taskTitle}}**\nTime: **{{dueAt}}**\n\nIf you need to reschedule, please reply to this email.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'Consultation reminder

Dear {{fullName}},

This is a reminder of your appointment with xFlow AI:

{{taskTitle}}
Time: {{dueAt}}

If you need to reschedule, please reply to this email.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CONTRACT_SIGN_REMINDER' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('CONTRACT_SIGN_REMINDER', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Nhắc ký hợp đồng', N'Nhắc ký hợp đồng {{contractCode}} – {{contractTitle}}',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Nhắc ký hợp đồng</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính gửi {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Hợp đồng <strong>{{contractCode}}</strong> ({{contractTitle}}) đã được xFlow AI gửi tới anh/chị và đang chờ ký.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Anh/chị vui lòng xem lại và ký hợp đồng để hai bên bắt đầu triển khai đúng kế hoạch. Nếu cần điều chỉnh điều khoản, vui lòng trả lời email này.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Nhắc ký hợp đồng","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính gửi {{customerName}},\n\nHợp đồng **{{contractCode}}** ({{contractTitle}}) đã được xFlow AI gửi tới anh/chị và đang chờ ký.\n\nAnh/chị vui lòng xem lại và ký hợp đồng để hai bên bắt đầu triển khai đúng kế hoạch. Nếu cần điều chỉnh điều khoản, vui lòng trả lời email này.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'Nhắc ký hợp đồng

Kính gửi {{customerName}},

Hợp đồng {{contractCode}} ({{contractTitle}}) đã được xFlow AI gửi tới anh/chị và đang chờ ký.

Anh/chị vui lòng xem lại và ký hợp đồng để hai bên bắt đầu triển khai đúng kế hoạch. Nếu cần điều chỉnh điều khoản, vui lòng trả lời email này.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='CONTRACT_SIGN_REMINDER' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('CONTRACT_SIGN_REMINDER', 'EMAIL', 'TRANSACTIONAL', 'en', N'Contract signing reminder', N'Reminder to sign contract {{contractCode}} – {{contractTitle}}',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Contract signing reminder</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Contract <strong>{{contractCode}}</strong> ({{contractTitle}}) has been sent to you by xFlow AI and is awaiting signature.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Please review and sign it so that both parties can start the implementation as planned. If any terms need adjusting, reply to this email.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Contract signing reminder","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{customerName}},\n\nContract **{{contractCode}}** ({{contractTitle}}) has been sent to you by xFlow AI and is awaiting signature.\n\nPlease review and sign it so that both parties can start the implementation as planned. If any terms need adjusting, reply to this email.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'Contract signing reminder

Dear {{customerName}},

Contract {{contractCode}} ({{contractTitle}}) has been sent to you by xFlow AI and is awaiting signature.

Please review and sign it so that both parties can start the implementation as planned. If any terms need adjusting, reply to this email.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PAYMENT_REMINDER' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PAYMENT_REMINDER', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Nhắc thanh toán', N'Nhắc thanh toán {{installmentName}} – hợp đồng {{contractCode}}',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Nhắc thanh toán</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính gửi {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">xFlow AI xin thông báo đợt thanh toán <strong>{{installmentName}}</strong> của hợp đồng <strong>{{contractCode}}</strong> đến hạn ngày <strong>{{dueDate}}</strong>.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Số tiền còn phải thanh toán: <strong>{{remainingAmount}} {{currency}}</strong>.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Nếu anh/chị đã thanh toán, vui lòng bỏ qua email này hoặc gửi chứng từ để chúng tôi đối soát.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Nhắc thanh toán","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính gửi {{customerName}},\n\nxFlow AI xin thông báo đợt thanh toán **{{installmentName}}** của hợp đồng **{{contractCode}}** đến hạn ngày **{{dueDate}}**.\n\nSố tiền còn phải thanh toán: **{{remainingAmount}} {{currency}}**.\n\nNếu anh/chị đã thanh toán, vui lòng bỏ qua email này hoặc gửi chứng từ để chúng tôi đối soát.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'Nhắc thanh toán

Kính gửi {{customerName}},

xFlow AI xin thông báo đợt thanh toán {{installmentName}} của hợp đồng {{contractCode}} đến hạn ngày {{dueDate}}.

Số tiền còn phải thanh toán: {{remainingAmount}} {{currency}}.

Nếu anh/chị đã thanh toán, vui lòng bỏ qua email này hoặc gửi chứng từ để chúng tôi đối soát.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='PAYMENT_REMINDER' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('PAYMENT_REMINDER', 'EMAIL', 'TRANSACTIONAL', 'en', N'Payment reminder', N'Payment reminder: {{installmentName}} – contract {{contractCode}}',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Payment reminder</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">The instalment <strong>{{installmentName}}</strong> of contract <strong>{{contractCode}}</strong> is due on <strong>{{dueDate}}</strong>.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Amount outstanding: <strong>{{remainingAmount}} {{currency}}</strong>.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">If you have already paid, please ignore this email or send us the payment proof for reconciliation.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Payment reminder","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{customerName}},\n\nThe instalment **{{installmentName}}** of contract **{{contractCode}}** is due on **{{dueDate}}**.\n\nAmount outstanding: **{{remainingAmount}} {{currency}}**.\n\nIf you have already paid, please ignore this email or send us the payment proof for reconciliation.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'Payment reminder

Dear {{customerName}},

The instalment {{installmentName}} of contract {{contractCode}} is due on {{dueDate}}.

Amount outstanding: {{remainingAmount}} {{currency}}.

If you have already paid, please ignore this email or send us the payment proof for reconciliation.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='IMPLEMENTATION_GUIDE' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('IMPLEMENTATION_GUIDE', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Hướng dẫn triển khai', N'Hướng dẫn triển khai dự án {{projectName}}',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Hướng dẫn triển khai</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính gửi {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dự án <strong>{{projectName}}</strong> ({{projectCode}}) đã được khởi động. Để triển khai thuận lợi, anh/chị vui lòng:</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">1. Cử đầu mối phụ trách phía doanh nghiệp.<br>2. Chuẩn bị dữ liệu ban đầu theo danh mục mà quản lý dự án gửi kèm.<br>3. Đăng nhập cổng khách hàng để theo dõi tiến độ, tài liệu và gửi yêu cầu hỗ trợ.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Quản lý dự án của xFlow AI sẽ liên hệ để thống nhất lịch làm việc.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Hướng dẫn triển khai","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính gửi {{customerName}},\n\nDự án **{{projectName}}** ({{projectCode}}) đã được khởi động. Để triển khai thuận lợi, anh/chị vui lòng:\n\n1. Cử đầu mối phụ trách phía doanh nghiệp.\n2. Chuẩn bị dữ liệu ban đầu theo danh mục mà quản lý dự án gửi kèm.\n3. Đăng nhập cổng khách hàng để theo dõi tiến độ, tài liệu và gửi yêu cầu hỗ trợ.\n\nQuản lý dự án của xFlow AI sẽ liên hệ để thống nhất lịch làm việc.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'Hướng dẫn triển khai

Kính gửi {{customerName}},

Dự án {{projectName}} ({{projectCode}}) đã được khởi động. Để triển khai thuận lợi, anh/chị vui lòng:

1. Cử đầu mối phụ trách phía doanh nghiệp.
2. Chuẩn bị dữ liệu ban đầu theo danh mục mà quản lý dự án gửi kèm.
3. Đăng nhập cổng khách hàng để theo dõi tiến độ, tài liệu và gửi yêu cầu hỗ trợ.

Quản lý dự án của xFlow AI sẽ liên hệ để thống nhất lịch làm việc.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='IMPLEMENTATION_GUIDE' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('IMPLEMENTATION_GUIDE', 'EMAIL', 'TRANSACTIONAL', 'en', N'Implementation guide', N'Implementation guide for project {{projectName}}',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Implementation guide</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Project <strong>{{projectName}}</strong> ({{projectCode}}) has started. For a smooth implementation, please:</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">1. Appoint a contact person on your side.<br>2. Prepare the initial data listed by the project manager.<br>3. Sign in to the customer portal to follow progress, documents and support requests.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">The xFlow AI project manager will contact you to agree on the work schedule.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Implementation guide","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{customerName}},\n\nProject **{{projectName}}** ({{projectCode}}) has started. For a smooth implementation, please:\n\n1. Appoint a contact person on your side.\n2. Prepare the initial data listed by the project manager.\n3. Sign in to the customer portal to follow progress, documents and support requests.\n\nThe xFlow AI project manager will contact you to agree on the work schedule.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'Implementation guide

Dear {{customerName}},

Project {{projectName}} ({{projectCode}}) has started. For a smooth implementation, please:

1. Appoint a contact person on your side.
2. Prepare the initial data listed by the project manager.
3. Sign in to the customer portal to follow progress, documents and support requests.

The xFlow AI project manager will contact you to agree on the work schedule.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='POST_ACCEPTANCE_CARE' AND Channel='EMAIL' AND Language='vi' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('POST_ACCEPTANCE_CARE', 'EMAIL', 'TRANSACTIONAL', 'vi', N'Chăm sóc sau nghiệm thu', N'Cảm ơn anh/chị đã đồng hành cùng dự án {{projectName}}',
 N'<!DOCTYPE html>
<html lang="vi" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">Chăm sóc sau nghiệm thu</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Kính gửi {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dự án <strong>{{projectName}}</strong> đã được nghiệm thu. Cảm ơn anh/chị đã đồng hành cùng xFlow AI trong suốt quá trình triển khai.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trong thời gian vận hành, anh/chị có thể gửi yêu cầu hỗ trợ qua cổng khách hàng hoặc trả lời email này. Chúng tôi rất mong nhận được góp ý của anh/chị để phục vụ tốt hơn.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Trân trọng,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Giải pháp phần mềm doanh nghiệp<br>Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Hủy đăng ký nhận email</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"Chăm sóc sau nghiệm thu","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Kính gửi {{customerName}},\n\nDự án **{{projectName}}** đã được nghiệm thu. Cảm ơn anh/chị đã đồng hành cùng xFlow AI trong suốt quá trình triển khai.\n\nTrong thời gian vận hành, anh/chị có thể gửi yêu cầu hỗ trợ qua cổng khách hàng hoặc trả lời email này. Chúng tôi rất mong nhận được góp ý của anh/chị để phục vụ tốt hơn.\n\nTrân trọng,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Giải pháp phần mềm doanh nghiệp\nBạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.","unsubscribeLabel":"Hủy đăng ký nhận email"}]}',
 N'Chăm sóc sau nghiệm thu

Kính gửi {{customerName}},

Dự án {{projectName}} đã được nghiệm thu. Cảm ơn anh/chị đã đồng hành cùng xFlow AI trong suốt quá trình triển khai.

Trong thời gian vận hành, anh/chị có thể gửi yêu cầu hỗ trợ qua cổng khách hàng hoặc trả lời email này. Chúng tôi rất mong nhận được góp ý của anh/chị để phục vụ tốt hơn.

Trân trọng,
xFlow AI

----------

----------
xFlow AI – Giải pháp phần mềm doanh nghiệp
Bạn nhận email này vì đã liên hệ hoặc sử dụng dịch vụ của xFlow AI.
Hủy đăng ký nhận email: {{unsubscribeUrl}}');

IF NOT EXISTS (SELECT 1 FROM mkt.MessageTemplates WHERE Code='POST_ACCEPTANCE_CARE' AND Channel='EMAIL' AND Language='en' AND IsDeleted=0)
INSERT INTO mkt.MessageTemplates (Code, Channel, Purpose, Language, Name, Subject, Body, ProductLine, DesignJson, TextBody) VALUES
('POST_ACCEPTANCE_CARE', 'EMAIL', 'TRANSACTIONAL', 'en', N'Post-acceptance care', N'Thank you for completing project {{projectName}} with us',
 N'<!DOCTYPE html>
<html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="x-apple-disable-message-reformatting"><meta name="format-detection" content="telephone=no,address=no,email=no,date=no"><title></title><style>body{margin:0;padding:0;}table{border-collapse:collapse;}img{border:0;outline:none;text-decoration:none;}a{color:#2563eb;}@media only screen and (max-width:620px){.xf-container{width:100%!important;}.xf-col{display:block!important;width:100%!important;max-width:100%!important;}.xf-img{width:100%!important;height:auto!important;}.xf-pad{padding-left:16px!important;padding-right:16px!important;}}</style></head><body style="margin:0;padding:0;background-color:#f4f5f7;"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background-color:#f4f5f7;"><tr><td align="center" style="padding:24px 8px;"><table role="presentation" class="xf-container" width="600" cellpadding="0" cellspacing="0" border="0" style="width:600px;max-width:600px;background-color:#ffffff;font-family:Arial, Helvetica, sans-serif;color:#1f2937;"><tr><td class="xf-pad" align="left" style="padding:24px 32px;background-color:#1d4ed8;"><div style="font-size:22px;line-height:30px;font-weight:bold;color:#ffffff;">After acceptance</div></td></tr><tr><td class="xf-pad" align="left" style="padding:16px 32px;"><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Dear {{customerName}},</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Project <strong>{{projectName}}</strong> has been accepted. Thank you for working with xFlow AI throughout the implementation.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">During operation you can raise support requests through the customer portal or by replying to this email. We would value your feedback to serve you better.</p><p style="margin:0 0 12px 0;font-size:15px;line-height:24px;color:#1f2937;">Best regards,<br>xFlow AI</p></td></tr><tr><td class="xf-pad" style="padding:8px 32px;"><div style="border-top:1px solid #e5e7eb;font-size:1px;line-height:1px;">&nbsp;</div></td></tr><tr><td class="xf-pad" align="center" style="padding:20px 32px;background-color:#f9fafb;font-size:12px;line-height:18px;color:#6b7280;"><p style="margin:0 0 8px 0;">xFlow AI – Business software solutions<br>You receive this email because you contacted or use the services of xFlow AI.</p><p style="margin:0;"><a href="{{unsubscribeUrl}}" target="_blank" style="color:#6b7280;text-decoration:underline;">Unsubscribe</a></p></td></tr></table></td></tr></table></body></html>',
 NULL,
 N'{"version":1,"settings":{"backgroundColor":"#f4f5f7","contentColor":"#ffffff","textColor":"#1f2937","linkColor":"#2563eb"},"blocks":[{"type":"header","title":"After acceptance","align":"left","backgroundColor":"#1d4ed8","textColor":"#ffffff"},{"type":"text","text":"Dear {{customerName}},\n\nProject **{{projectName}}** has been accepted. Thank you for working with xFlow AI throughout the implementation.\n\nDuring operation you can raise support requests through the customer portal or by replying to this email. We would value your feedback to serve you better.\n\nBest regards,\nxFlow AI"},{"type":"divider"},{"type":"footer","text":"xFlow AI – Business software solutions\nYou receive this email because you contacted or use the services of xFlow AI.","unsubscribeLabel":"Unsubscribe"}]}',
 N'After acceptance

Dear {{customerName}},

Project {{projectName}} has been accepted. Thank you for working with xFlow AI throughout the implementation.

During operation you can raise support requests through the customer portal or by replying to this email. We would value your feedback to serve you better.

Best regards,
xFlow AI

----------

----------
xFlow AI – Business software solutions
You receive this email because you contacted or use the services of xFlow AI.
Unsubscribe: {{unsubscribeUrl}}');

GO
