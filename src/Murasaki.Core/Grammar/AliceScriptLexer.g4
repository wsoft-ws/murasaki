// AliceScript 字句文法 (murasaki)
// Losetta の字句規則を ANTLR4 で再定義したものです。
// キーワードは大文字小文字を区別し(小文字のみ)、識別子の大文字小文字の区別は意味解析側で無視します。
lexer grammar AliceScriptLexer;

// ---- 空白・コメント ----
WS            : [ \t\r\n\u000C 　﻿]+ -> channel(HIDDEN);
LINE_COMMENT  : '//' ~[\r\n]* -> channel(HIDDEN);
BLOCK_COMMENT : '/*' .*? '*/' -> channel(HIDDEN);

// ---- キーワード ----
VAR        : 'var';
CONST      : 'const';
READONLY   : 'readonly';
PUBLIC     : 'public';
PRIVATE    : 'private';
PROTECTED  : 'protected';
VIRTUAL    : 'virtual';
OVERRIDE   : 'override';
COMMAND    : 'command';
EXTONLY    : 'extonly';
FUNCTION   : 'function';
CLASS      : 'class';
ENUM       : 'enum';
NEW        : 'new';
RETURN     : 'return';
BREAK      : 'break';
CONTINUE   : 'continue';
IF         : 'if';
ELIF       : 'elif';
ELSE       : 'else';
WHILE      : 'while';
DO         : 'do';
FOR        : 'for';
FOREACH    : 'foreach';
IN         : 'in';
SWITCH     : 'switch';
CASE       : 'case';
DEFAULT    : 'default';
TRY        : 'try';
CATCH      : 'catch';
WHEN       : 'when';
FINALLY    : 'finally';
THROW      : 'throw';
USING      : 'using';
NAMESPACE  : 'namespace';
DELEGATE   : 'delegate';
IS         : 'is';
AS         : 'as';
NOT        : 'not';
THIS       : 'this';
REF        : 'ref';
PARAMS     : 'params';
REQUIRES   : 'requires';
ENSURES    : 'ensures';
TRUE       : 'true';
FALSE      : 'false';
NULL       : 'null';

// ---- 型キーワード ----
T_STRING   : 'string';
T_NUMBER   : 'number';
T_ARRAY    : 'array';
T_BYTES    : 'bytes';
T_OBJECT   : 'object';
T_BOOL     : 'bool';
T_VARIABLE : 'variable';
T_VOID     : 'void';

// ---- 数値リテラル ----
HEX_NUMBER : '0' [xX] [0-9a-fA-F] [0-9a-fA-F_]*;
OCT_NUMBER : '0' [oO] [0-7] [0-7_]*;
BIN_NUMBER : '0' [bB] [01] [01_]*;
NUMBER     : DIGITS ('.' DIGITS)? EXPONENT?
           | '.' DIGITS EXPONENT?
           ;

// ---- 文字列リテラル ----
// $"..." : 文字列補間, u8"..." : UTF-8 バイト列, @"..." : 逐語的文字列
INTERP_STRING   : '$' ( '"' (DQ_INTERP_CHAR | INTERP_HOLE)* '"' | '\'' (SQ_INTERP_CHAR | INTERP_HOLE)* '\'' );
UTF8_STRING     : 'u8' (DQ_BODY | SQ_BODY);
VERBATIM_STRING : '@' '"' ( ~'"' | '""' )* '"';
STRING          : DQ_BODY | SQ_BODY;

// ---- 演算子・区切り記号 ----
SPREAD         : '...';
ARROW          : '=>';
STRICT_EQ      : '===';
STRICT_NEQ     : '!==';
EQ             : '==';
NEQ            : '!=';
LE             : '<=';
GE             : '>=';
AND            : '&&';
OR             : '||';
NULL_ASSIGN    : '??=';
NULL_COALESCE  : '??';
NULL_DOT       : '?.';
INC            : '++';
DEC            : '--';
POW_ASSIGN     : '**=';
POW            : '**';
SHL_ASSIGN     : '<<=';
SHR_ASSIGN     : '>>=';
SHL            : '<<';
SHR            : '>>';
ADD_ASSIGN     : '+=';
SUB_ASSIGN     : '-=';
MUL_ASSIGN     : '*=';
DIV_ASSIGN     : '/=';
MOD_ASSIGN     : '%=';
AND_ASSIGN     : '&=';
OR_ASSIGN      : '|=';
XOR_ASSIGN     : '^=';
ASSIGN         : '=';
LT             : '<';
GT             : '>';
PLUS           : '+';
MINUS          : '-';
STAR           : '*';
SLASH          : '/';
PERCENT        : '%';
AMP            : '&';
PIPE           : '|';
CARET          : '^';
BANG           : '!';
TILDE          : '~';
QUESTION       : '?';
COLON          : ':';
SEMI           : ';';
COMMA          : ',';
DOT            : '.';
LPAREN         : '(';
RPAREN         : ')';
LBRACK         : '[';
RBRACK         : ']';
LBRACE         : '{';
RBRACE         : '}';

// ---- 識別子 ----
// Losetta の IDENTIFIER_PATTERN に準拠 (先頭は文字またはアンダースコア)
IDENTIFIER : ID_START ID_PART*;

// 上記のいずれにも当てはまらない文字
ERROR_CHAR : .;

// ---- フラグメント ----
fragment DIGITS   : [0-9] [0-9_]*;
fragment EXPONENT : [eE] [+-]? [0-9]+;
fragment DQ_BODY  : '"' ( '\\' . | ~["\\\r\n] )* '"';
fragment SQ_BODY  : '\'' ( '\\' . | ~['\\\r\n] )* '\'';
// 文字列補間 ($"...{式}...") の本文。埋め込み式の中には文字列や波括弧を含めることができます
fragment DQ_INTERP_CHAR : '\\' . | '{{' | '}}' | ~["\\\r\n{}];
fragment SQ_INTERP_CHAR : '\\' . | '{{' | '}}' | ~['\\\r\n{}];
fragment INTERP_HOLE    : '{' ( ~[{}"'\r\n] | DQ_BODY | SQ_BODY | INTERP_HOLE )* '}';
fragment ID_START : [\p{Lu}\p{Ll}\p{Lt}\p{Lm}\p{Lo}\p{Nl}_];
fragment ID_PART  : [\p{Lu}\p{Ll}\p{Lt}\p{Lm}\p{Lo}\p{Nl}\p{Mn}\p{Mc}\p{Pc}\p{Nd}\p{Cf}];
